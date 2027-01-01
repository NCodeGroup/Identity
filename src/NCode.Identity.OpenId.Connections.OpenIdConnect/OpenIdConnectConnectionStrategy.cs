// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using NCode.Buffers;
using NCode.Identity.OpenId.Client;
using NCode.Identity.Settings;
using NCode.Jose.Json;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// The <c>oidc</c> connection strategy: a connection that trusts one upstream OpenID provider and signs users in
/// through it with the authorization code flow and PKCE.
/// </summary>
// See ADR-1562, ADR-1563 and ADR-1564.
internal sealed class OpenIdConnectConnectionStrategy(
    IConnectionClaimMappingValidator claimMappingValidator,
    OpenIdConnectProvider provider,
    ITokenClient tokenClient,
    IIdTokenValidator idTokenValidator,
    TimeProvider timeProvider
) : IRedirectConnectionStrategy
{
    private const int RandomSizeBytes = 32;
    private const int MaxVerifierBytes = 64;

    private const string ErrorParameter = "error";
    private const string IssuerParameter = OpenIdProtocol.Parameters.IssuerShort;
    private const string CodeParameter = OpenIdProtocol.Parameters.AuthorizationCode;
    private const string AmrClaim = "amr";

    private static HashSet<string> ExcludedClaims { get; } =
        new(StringComparer.Ordinal)
        {
            OpenIdProtocol.Parameters.IssuerShort,
            "aud",
            OpenIdProtocol.Parameters.Expiration,
            OpenIdProtocol.Parameters.IssuedAt,
            "nbf",
            OpenIdProtocol.Parameters.Nonce,
            OpenIdProtocol.Parameters.AccessTokenHash,
            OpenIdProtocol.Parameters.CodeHash,
            "azp",
            "sid",
            OpenIdProtocol.Parameters.AuthTime,
            AmrClaim,
        };

    private IConnectionClaimMappingValidator ClaimMappingValidator { get; } = claimMappingValidator;

    private OpenIdConnectProvider Provider { get; } = provider;

    private ITokenClient TokenClient { get; } = tokenClient;

    private IIdTokenValidator IdTokenValidator { get; } = idTokenValidator;

    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public string Name => ConnectionStrategyNames.OpenIdConnect;

    /// <inheritdoc />
    public string SignInMethod => ConnectionSignInMethods.Redirect;

    /// <inheritdoc />
    public IReadOnlyCollection<string> CredentialOptions { get; } =
    [
        OpenIdConnectConnectionOptions.IssuerMember,
        OpenIdConnectConnectionOptions.ClientIdMember,
        OpenIdConnectConnectionOptions.ClientAuthenticationMethodMember,
    ];

    /// <inheritdoc />
    public string? IssuerOption => OpenIdConnectConnectionOptions.IssuerMember;

    /// <inheritdoc />
    public string StateParameterName => "state";

    /// <inheritdoc />
    public bool AcceptsFormPost => false;

    /// <inheritdoc />
    public string? ValidateOptions(JsonElement options, IReadOnlySettingCollection tenantSettings)
    {
        if (!OpenIdConnectConnectionOptions.TryParse(options, out _, out var error))
        {
            return error;
        }

        return options.TryGetProperty(
            ConnectionClaimMappingMembers.ClaimMapping,
            out var claimMapping
        )
            ? ClaimMappingValidator.Validate(claimMapping, tenantSettings)
            : null;
    }

    /// <inheritdoc />
    public string? ValidateOptionsChange(
        JsonElement current,
        JsonElement proposed,
        bool hasDependents
    )
    {
        if (!hasDependents)
        {
            return null;
        }

        var currentIssuer = ReadIssuer(current);
        var proposedIssuer = ReadIssuer(proposed);
        return string.Equals(currentIssuer, proposedIssuer, StringComparison.Ordinal)
            ? null
            : "issuer: cannot change while the connection has federated identities.";
    }

    /// <inheritdoc />
    public async ValueTask<RedirectSignInStart> BeginAsync(
        RedirectSignInBeginContext context,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(context);

        var connection = context.Connection;
        var optionsDocument = connection.Connection.Options;
        if (!OpenIdConnectConnectionOptions.TryParse(optionsDocument, out var options, out _))
        {
            throw new InvalidOperationException("The connection's options are invalid.");
        }

        var metadata = await Provider.GetMetadataOrDefaultAsync(
            connection,
            options,
            cancellationToken
        );
        if (metadata is null)
        {
            throw new InvalidOperationException("The provider's metadata is unavailable.");
        }

        var authorizationEndpoint = metadata.AuthorizationEndpoint;
        if (string.IsNullOrEmpty(authorizationEndpoint))
        {
            throw new InvalidOperationException("The provider has no authorization endpoint.");
        }

        var nonce = CreateRandomValue();
        var codeVerifier = CreateRandomValue();
        var codeChallenge = CreateCodeChallenge(codeVerifier);
        var scope = string.Join(' ', options.Scopes);

        var parameters = new List<string>
        {
            CreateParameter("response_type", "code"),
            CreateParameter("client_id", options.ClientId),
            CreateParameter("redirect_uri", context.CallbackUri),
            CreateParameter("scope", scope),
            CreateParameter("state", context.State),
            CreateParameter("nonce", nonce),
            CreateParameter("code_challenge", codeChallenge),
            CreateParameter("code_challenge_method", "S256"),
        };

        if (context.ForceAuthentication)
        {
            var prompt = CreateParameter("prompt", "login");
            parameters.Add(prompt);
        }

        long? maxAgeSeconds = null;
        if (context.MaxAge is { } maxAge)
        {
            maxAgeSeconds = (long)maxAge.TotalSeconds;
            var maxAgeText = maxAgeSeconds.Value.ToString(CultureInfo.InvariantCulture);
            var maxAgeParameter = CreateParameter("max_age", maxAgeText);
            parameters.Add(maxAgeParameter);
        }

        var query = string.Join('&', parameters);
        var separator = authorizationEndpoint.Contains('?') ? '&' : '?';

        var startedAt = TimeProvider.GetUtcNow().ToUnixTimeSeconds();
        var state = new OpenIdConnectKeptState(nonce, codeVerifier, maxAgeSeconds, startedAt);
        var keptState = JsonSerializer.SerializeToElement(
            state,
            OpenIdConnectJsonContext.Default.OpenIdConnectKeptState
        );

        return new RedirectSignInStart
        {
            RedirectUri = $"{authorizationEndpoint}{separator}{query}",
            KeptState = keptState,
        };
    }

    /// <inheritdoc />
    public async ValueTask<RedirectSignInResult> CompleteAsync(
        RedirectSignInCompleteContext context,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(context);

        var connection = context.Connection;
        var optionsDocument = connection.Connection.Options;
        if (!OpenIdConnectConnectionOptions.TryParse(optionsDocument, out var options, out _))
        {
            throw new InvalidOperationException("The connection's options are invalid.");
        }

        var parameters = context.Parameters;
        if (parameters.ContainsKey(ErrorParameter))
        {
            return RedirectSignInResult.Fail("provider_error");
        }

        var hasIssuer = parameters.TryGetValue(IssuerParameter, out var issuer);
        if (hasIssuer && !string.Equals(issuer, options.Issuer, StringComparison.Ordinal))
        {
            return RedirectSignInResult.Fail("issuer_mismatch");
        }

        var metadata = await Provider.GetMetadataOrDefaultAsync(
            connection,
            options,
            cancellationToken
        );
        if (metadata is { AuthorizationResponseIssParameterSupported: true } && !hasIssuer)
        {
            return RedirectSignInResult.Fail("missing_issuer");
        }

        if (metadata is null)
        {
            return RedirectSignInResult.Fail("invalid_metadata");
        }

        if (!parameters.TryGetValue(CodeParameter, out var code) || string.IsNullOrEmpty(code))
        {
            return RedirectSignInResult.Fail("invalid_response");
        }

        var keptState = JsonSerializer.Deserialize(
            context.KeptState,
            OpenIdConnectJsonContext.Default.OpenIdConnectKeptState
        );
        if (keptState is null)
        {
            return RedirectSignInResult.Fail("invalid_response");
        }

        using var credentials = await Provider.GetCredentialsAsync(connection, cancellationToken);
        if (!HasCredential(options, credentials))
        {
            return RedirectSignInResult.Fail("missing_credential");
        }

        var registration = Provider.CreateRegistration(options, credentials.Keys);
        var tokenRequest = new AuthorizationCodeTokenRequest(
            code,
            context.CallbackUri,
            keptState.CodeVerifier
        );

        TokenResult tokenResult;
        try
        {
            tokenResult = await TokenClient.RequestTokenAsync(
                registration,
                tokenRequest,
                cancellationToken
            );
        }
        catch (Exception exception)
            when (exception is OpenIdProviderException or HttpRequestException)
        {
            return RedirectSignInResult.Fail("token_request_failed");
        }

        var idToken = tokenResult.Response?.IdToken;
        if (string.IsNullOrEmpty(idToken))
        {
            return RedirectSignInResult.Fail("token_request_failed");
        }

        TimeSpan? maxAge = keptState.MaxAgeSeconds is { } maxAgeSeconds
            ? TimeSpan.FromSeconds(maxAgeSeconds)
            : null;
        var validationRequest = new IdTokenValidationRequest
        {
            IdToken = idToken,
            Nonce = keptState.Nonce,
            MaxAge = maxAge,
            AccessToken = tokenResult.Response?.AccessToken,
        };

        IdTokenValidationResult validation;
        try
        {
            validation = await IdTokenValidator.ValidateAsync(
                registration,
                validationRequest,
                cancellationToken
            );
        }
        catch (OpenIdProviderException)
        {
            return RedirectSignInResult.Fail("invalid_id_token");
        }

        if (!validation.IsValid)
        {
            var failure =
                validation.FailureCode == TokenValidationFailureCodes.InvalidAuthTime
                    ? "authentication_too_old"
                    : "invalid_id_token";
            return RedirectSignInResult.Fail(failure);
        }

        var identity = CreateIdentity(options, validation.Payload);
        return identity is null
            ? RedirectSignInResult.Fail("invalid_id_token")
            : RedirectSignInResult.Success(identity);
    }

    private static bool HasCredential(
        OpenIdConnectConnectionOptions options,
        ConnectionCredentials credentials
    )
    {
        var isPrivateKeyJwt = string.Equals(
            options.ClientAuthenticationMethod,
            OpenIdProtocol.ClientAuthenticationMethods.PrivateKeyJwt,
            StringComparison.Ordinal
        );

        foreach (var key in credentials.Keys)
        {
            if (isPrivateKeyJwt ? key is AsymmetricSecretKey : key is SymmetricSecretKey)
            {
                return true;
            }
        }

        return false;
    }

    private static UpstreamIdentity? CreateIdentity(
        OpenIdConnectConnectionOptions options,
        JsonElement payload
    )
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var hasSubject = payload.TryGetProperty(
            OpenIdProtocol.Parameters.Subject,
            out var subjectElement
        );
        if (!hasSubject || subjectElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var subject = subjectElement.GetString();
        if (string.IsNullOrEmpty(subject))
        {
            return null;
        }

        var issuer = ReadString(payload, OpenIdProtocol.Parameters.IssuerShort);
        var claims = ImmutableArray.CreateBuilder<Claim>();
        foreach (var property in payload.EnumerateObject())
        {
            if (ExcludedClaims.Contains(property.Name))
            {
                continue;
            }

            AddClaims(claims, property.Name, property.Value);
        }

        return new UpstreamIdentity
        {
            Subject = subject,
            Issuer = issuer,
            Claims = claims.ToImmutable(),
            ClaimMapping = options.ClaimMapping,
            DefaultClaims = OpenIdConnectConnectionOptions.DefaultClaims,
            AuthenticationTime = ReadAuthenticationTime(payload),
            AuthenticationMethods = ReadAuthenticationMethods(payload),
        };
    }

    private static void AddClaims(
        ImmutableArray<Claim>.Builder claims,
        string name,
        JsonElement value
    )
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    AddClaims(claims, name, item);
                }

                break;

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                break;

            case JsonValueKind.String:
                var text = value.GetString() ?? string.Empty;
                var textClaim = new Claim(name, text);
                claims.Add(textClaim);
                break;

            default:
                var raw = value.GetRawText();
                var rawClaim = new Claim(name, raw);
                claims.Add(rawClaim);
                break;
        }
    }

    private static string? ReadString(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static DateTimeOffset? ReadAuthenticationTime(JsonElement payload)
    {
        if (
            !payload.TryGetProperty(OpenIdProtocol.Parameters.AuthTime, out var element)
            || !element.TryGetNumericDate(out var authenticationTime)
        )
        {
            return null;
        }

        return authenticationTime;
    }

    private static ImmutableArray<string> ReadAuthenticationMethods(JsonElement payload)
    {
        if (
            !payload.TryGetProperty(AmrClaim, out var element)
            || element.ValueKind != JsonValueKind.Array
        )
        {
            return [];
        }

        var methods = ImmutableArray.CreateBuilder<string>();
        foreach (var item in element.EnumerateArray())
        {
            var method = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (!string.IsNullOrEmpty(method))
            {
                methods.Add(method);
            }
        }

        return methods.ToImmutable();
    }

    private static string CreateParameter(string name, string value)
    {
        var escaped = Uri.EscapeDataString(value);
        return $"{name}={escaped}";
    }

    private static string CreateRandomValue() =>
        BinaryTextEncoding.CreateRandomString(RandomSizeBytes, BinaryTextFormat.Base64UrlStrict);

    private static string CreateCodeChallenge(string codeVerifier)
    {
        Span<byte> verifierBytes = stackalloc byte[MaxVerifierBytes];
        var length = SecureEncoding.ASCII.GetBytes(codeVerifier, verifierBytes);
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(verifierBytes[..length], digest);
        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
    }

    private static string? ReadIssuer(JsonElement options) =>
        options.ValueKind == JsonValueKind.Object
        && options.TryGetProperty(OpenIdConnectConnectionOptions.IssuerMember, out var issuer)
        && issuer.ValueKind == JsonValueKind.String
            ? issuer.GetString()
            : null;
}
