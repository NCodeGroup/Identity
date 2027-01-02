// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using NCode.Buffers;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Settings;
using NCode.Jose;
using NCode.Jose.Algorithms;
using NCode.Jose.Json;
using NCode.Jwt.Validation;
using NCode.Secrets.Collections;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// The <c>oidc</c> connection strategy: a connection that trusts one upstream OpenID provider, signs users in through
/// it with the authorization code flow and PKCE, and judges the tokens it issued.
/// </summary>
// See ADR-1562, ADR-1563, ADR-1564 and ADR-1565.
internal sealed class OpenIdConnectConnectionStrategy(
    IConnectionClaimMappingValidator claimMappingValidator,
    OpenIdConnectProvider provider,
    ITokenClient tokenClient,
    IIdTokenValidator idTokenValidator,
    IAlgorithmCollectionProvider algorithmCollectionProvider,
    IJwtValidator jwtValidator,
    TimeProvider timeProvider
) : IRedirectConnectionStrategy, IPresentedTokenStrategy
{
    /// <summary>
    /// The number of random bytes behind each state, nonce and code verifier.
    /// </summary>
    private const int RandomSizeBytes = 32;

    /// <summary>
    /// The size of the buffer that holds the ASCII bytes of a code verifier.
    /// </summary>
    private const int MaxVerifierBytes = 64;

    /// <summary>
    /// Gets the claims of an upstream token that are protocol details, never mapped as user claims.
    /// </summary>
    private static HashSet<string> ExcludedClaims { get; } =
        new(StringComparer.Ordinal)
        {
            OpenIdProtocol.Parameters.IssuerShort,
            JoseClaimNames.Payload.Aud,
            OpenIdProtocol.Parameters.Expiration,
            OpenIdProtocol.Parameters.IssuedAt,
            JoseClaimNames.Payload.Nbf,
            OpenIdProtocol.Parameters.Nonce,
            OpenIdProtocol.Parameters.AccessTokenHash,
            OpenIdProtocol.Parameters.CodeHash,
            JoseClaimNames.Payload.Azp,
            JoseClaimNames.Payload.Sid,
            OpenIdProtocol.Parameters.AuthTime,
            JoseClaimNames.Payload.Amr,
        };

    private IConnectionClaimMappingValidator ClaimMappingValidator { get; } = claimMappingValidator;

    private OpenIdConnectProvider Provider { get; } = provider;

    private ITokenClient TokenClient { get; } = tokenClient;

    private IIdTokenValidator IdTokenValidator { get; } = idTokenValidator;

    private IAlgorithmCollectionProvider AlgorithmCollectionProvider { get; } =
        algorithmCollectionProvider;

    private IJwtValidator JwtValidator { get; } = jwtValidator;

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
    public string StateParameterName => OpenIdProtocol.Parameters.State;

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
        var options = ParseOptionsOrThrow(connection);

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

        if (
            metadata.CodeChallengeMethodsSupported is { } codeChallengeMethods
            && !codeChallengeMethods.Contains(
                OpenIdProtocol.CodeChallengeMethods.S256,
                StringComparer.Ordinal
            )
        )
        {
            throw new InvalidOperationException(
                "The provider does not support the S256 code challenge method."
            );
        }

        var nonce = CreateRandomValue();
        var codeVerifier = CreateRandomValue();
        var codeChallenge = CreateCodeChallenge(codeVerifier);
        var scope = string.Join(' ', options.Scopes);

        var parameters = new List<string>
        {
            CreateParameter(
                OpenIdProtocol.Parameters.ResponseType,
                OpenIdProtocol.ResponseTypes.Code
            ),
            CreateParameter(OpenIdProtocol.Parameters.ClientId, options.ClientId),
            CreateParameter(OpenIdProtocol.Parameters.RedirectUri, context.CallbackUri),
            CreateParameter(OpenIdProtocol.Parameters.Scope, scope),
            CreateParameter(OpenIdProtocol.Parameters.State, context.State),
            CreateParameter(OpenIdProtocol.Parameters.Nonce, nonce),
            CreateParameter(OpenIdProtocol.Parameters.CodeChallenge, codeChallenge),
            CreateParameter(
                OpenIdProtocol.Parameters.CodeChallengeMethod,
                OpenIdProtocol.CodeChallengeMethods.S256
            ),
        };

        if (context.ForceAuthentication)
        {
            var prompt = CreateParameter(
                OpenIdProtocol.Parameters.Prompt,
                OpenIdProtocol.PromptTypes.Login
            );
            parameters.Add(prompt);
        }

        long? maxAgeSeconds = null;
        if (context.MaxAge is { } maxAge)
        {
            maxAgeSeconds = (long)maxAge.TotalSeconds;
            var maxAgeText = maxAgeSeconds.Value.ToString(CultureInfo.InvariantCulture);
            var maxAgeParameter = CreateParameter(OpenIdProtocol.Parameters.MaxAge, maxAgeText);
            parameters.Add(maxAgeParameter);
        }

        var query = string.Join('&', parameters);
        var separator = authorizationEndpoint.Contains('?') ? '&' : '?';

        var state = new OpenIdConnectKeptState(nonce, codeVerifier, maxAgeSeconds);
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
        var options = ParseOptionsOrThrow(connection);

        var parameters = context.Parameters;
        if (parameters.ContainsKey(OpenIdProtocol.Parameters.ErrorCode))
        {
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.ProviderError);
        }

        var hasIssuer = parameters.TryGetValue(
            OpenIdProtocol.Parameters.IssuerShort,
            out var issuer
        );
        if (hasIssuer && !string.Equals(issuer, options.Issuer, StringComparison.Ordinal))
        {
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.IssuerMismatch);
        }

        var metadata = await Provider.GetMetadataOrDefaultAsync(
            connection,
            options,
            cancellationToken
        );
        if (metadata is { AuthorizationResponseIssParameterSupported: true } && !hasIssuer)
        {
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.MissingIssuer);
        }

        if (metadata is null)
        {
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.InvalidMetadata);
        }

        if (
            !parameters.TryGetValue(OpenIdProtocol.Parameters.AuthorizationCode, out var code)
            || string.IsNullOrEmpty(code)
        )
        {
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.InvalidResponse);
        }

        var keptState = JsonSerializer.Deserialize(
            context.KeptState,
            OpenIdConnectJsonContext.Default.OpenIdConnectKeptState
        );
        if (keptState is null)
        {
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.InvalidResponse);
        }

        using var credentials = await Provider.GetCredentialsAsync(connection, cancellationToken);
        if (!HasCredential(options, credentials))
        {
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.MissingCredential);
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
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.TokenRequestFailed);
        }

        var idToken = tokenResult.Response?.IdToken;
        if (string.IsNullOrEmpty(idToken))
        {
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.TokenRequestFailed);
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
            return RedirectSignInResult.Fail(RedirectSignInFailureReasons.InvalidIdToken);
        }

        if (!validation.IsValid)
        {
            var failure =
                validation.FailureCode == TokenValidationFailureCodes.InvalidAuthTime
                    ? RedirectSignInFailureReasons.AuthenticationTooOld
                    : RedirectSignInFailureReasons.InvalidIdToken;
            return RedirectSignInResult.Fail(failure);
        }

        var authenticationTime = ReadAuthenticationTime(validation.Payload);
        var identity = CreateIdentity(options, validation.Payload, authenticationTime);
        return identity is null
            ? RedirectSignInResult.Fail(RedirectSignInFailureReasons.InvalidIdToken)
            : RedirectSignInResult.Success(identity);
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> TokenTypeIdentifiers { get; } =
    [
        OpenIdProtocol.TokenTypeIdentifiers.IdToken,
        OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
        OpenIdProtocol.TokenTypeIdentifiers.Jwt,
    ];

    /// <inheritdoc />
    public bool TryReadIssuer(string token, [NotNullWhen(true)] out string? issuer)
    {
        issuer = null;
        ArgumentNullException.ThrowIfNull(token);

        if (!PresentedTokenPayloads.TryReadUnverifiedPayload(token, out var payload))
        {
            return false;
        }

        var value = OpenIdConnectConnectionOptions.ReadString(
            payload,
            OpenIdProtocol.Parameters.IssuerShort
        );
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        issuer = value;
        return true;
    }

    /// <inheritdoc />
    public bool NamesIssuer(JsonElement options, string issuer)
    {
        ArgumentNullException.ThrowIfNull(issuer);

        var optionsIssuer = ReadIssuer(options);
        return string.Equals(optionsIssuer, issuer, StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public PresentedTokenOptions GetPresentedTokenOptions(JsonElement options) =>
        OpenIdConnectConnectionOptions.TryParse(options, out var parsed, out _)
            ? parsed.PresentedTokens
            : PresentedTokenOptions.Empty;

    /// <inheritdoc />
    public async ValueTask<PresentedTokenStrategyResult> ValidateAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        string token,
        TimeSpan clockSkew,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(token);

        var options = ParseOptionsOrThrow(connection);

        var keys = await Provider.GetSigningKeysOrDefaultAsync(
            connection,
            options,
            cancellationToken
        );
        if (keys is null)
        {
            return PresentedTokenStrategyResult.Fail(
                PresentedTokenFailureReasons.ProviderUnavailable
            );
        }

        var algorithms = AlgorithmCollectionProvider.Collection.GetAsymmetricSignatureAlgorithms();
        var algorithmNames = algorithms.Select(algorithm => algorithm.Name).ToList();
        var parameters = new JwtValidationParameters
        {
            ClockSkew = clockSkew,
            ValidSignatureAlgorithms = algorithmNames,
            ValidKeyManagementAlgorithms = [],
            ValidContentEncryptionAlgorithms = [],
            ValidCompressionAlgorithms = [],
            ResolveValidationKeysAsync = (jose, _, _, ct) =>
                ResolvePresentedTokenKeysAsync(connection, options, keys, jose, ct),
        }
            .ValidateIssuer(options.Issuer)
            .ValidateTokenLifetime();

        var result = await JwtValidator.ValidateAsync(token, parameters, cancellationToken);
        if (!result.IsValid)
        {
            var exception = result.Exception;
            if (exception is OperationCanceledException)
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
            }

            return exception is JwtDecodeException or JwtSecretKeyNotFoundException
                ? PresentedTokenStrategyResult.Fail(PresentedTokenFailureReasons.InvalidSignature)
                : PresentedTokenStrategyResult.Fail(PresentedTokenFailureReasons.InvalidToken);
        }

        var header = result.DecodedJwt.Header;
        var payload = result.DecodedJwt.Payload;
        var authenticationTime = ReadPresentedAuthenticationTime(payload);
        var identity = CreateIdentity(options, payload, authenticationTime);
        return identity is null
            ? PresentedTokenStrategyResult.Fail(PresentedTokenFailureReasons.InvalidToken)
            : PresentedTokenStrategyResult.Success(identity, header, payload);
    }

    /// <summary>
    /// Resolves the keys that may verify a presented token: the cached keys, or the one its <c>kid</c> names after a
    /// refresh when the cache lacks it.
    /// </summary>
    private async ValueTask<IReadOnlyCollection<SecretKey>> ResolvePresentedTokenKeysAsync(
        ResolvedConnection connection,
        OpenIdConnectConnectionOptions options,
        ISecretKeyCollection keys,
        JoseToken jose,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var hasKeyId = jose.Header.TryGetPropertyValue<string>(
            JoseClaimNames.Header.Kid,
            out var kid
        );
        if (!hasKeyId || string.IsNullOrEmpty(kid))
        {
            return keys;
        }

        if (keys.TryGetByKeyId(kid, out var key))
        {
            return [key];
        }

        var refreshed = await Provider.RefreshSigningKeysOrDefaultAsync(
            connection,
            options,
            cancellationToken
        );
        return refreshed is not null && refreshed.TryGetByKeyId(kid, out key) ? [key] : [];
    }

    /// <summary>
    /// Reads the time the user authenticated from <c>auth_time</c>, or <c>iat</c> when it is absent, never later than
    /// now.
    /// </summary>
    private DateTimeOffset? ReadPresentedAuthenticationTime(JsonElement payload)
    {
        var authenticationTime = ReadAuthenticationTime(payload);
        authenticationTime ??= ReadNumericDate(payload, OpenIdProtocol.Parameters.IssuedAt);
        if (authenticationTime is not { } time)
        {
            return null;
        }

        var now = TimeProvider.GetUtcNow();
        return time > now ? now : time;
    }

    /// <summary>
    /// Determines whether the credentials hold a key that suits the connection's client authentication method.
    /// </summary>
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

    /// <summary>
    /// Creates the upstream identity of a validated payload.
    /// </summary>
    /// <returns>The identity, or <see langword="null"/> when the payload has no non-empty string <c>sub</c>.</returns>
    private static UpstreamIdentity? CreateIdentity(
        OpenIdConnectConnectionOptions options,
        JsonElement payload,
        DateTimeOffset? authenticationTime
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

        var issuer = OpenIdConnectConnectionOptions.ReadString(
            payload,
            OpenIdProtocol.Parameters.IssuerShort
        );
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
            AuthenticationTime = authenticationTime,
            AuthenticationMethods = ReadAuthenticationMethods(payload),
        };
    }

    /// <summary>
    /// Adds a claim for a JSON value, one for each item of an array and none for a null.
    /// </summary>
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

    /// <summary>
    /// Reads the <c>auth_time</c> claim as a date.
    /// </summary>
    private static DateTimeOffset? ReadAuthenticationTime(JsonElement payload) =>
        ReadNumericDate(payload, OpenIdProtocol.Parameters.AuthTime);

    /// <summary>
    /// Reads a claim that is a numeric date, or <see langword="null"/> when it is absent or not one.
    /// </summary>
    private static DateTimeOffset? ReadNumericDate(JsonElement payload, string name)
    {
        if (
            !payload.TryGetProperty(name, out var element)
            || !element.TryGetNumericDate(out var date)
        )
        {
            return null;
        }

        return date;
    }

    /// <summary>
    /// Reads the non-empty strings of the <c>amr</c> claim, or none when it is not an array.
    /// </summary>
    private static ImmutableArray<string> ReadAuthenticationMethods(JsonElement payload)
    {
        if (
            !payload.TryGetProperty(JoseClaimNames.Payload.Amr, out var element)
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

    /// <summary>
    /// Parses the options of a resolved connection, throwing when they are invalid.
    /// </summary>
    private static OpenIdConnectConnectionOptions ParseOptionsOrThrow(ResolvedConnection connection)
    {
        var optionsDocument = connection.Connection.Options;
        if (!OpenIdConnectConnectionOptions.TryParse(optionsDocument, out var options, out _))
        {
            throw new InvalidOperationException("The connection's options are invalid.");
        }

        return options;
    }

    /// <summary>
    /// Creates a query parameter whose value is escaped.
    /// </summary>
    private static string CreateParameter(string name, string value)
    {
        var escaped = Uri.EscapeDataString(value);
        return $"{name}={escaped}";
    }

    /// <summary>
    /// Creates an unguessable base64url value for a state, a nonce or a code verifier.
    /// </summary>
    private static string CreateRandomValue() =>
        BinaryTextEncoding.CreateRandomString(RandomSizeBytes, BinaryTextFormat.Base64UrlStrict);

    /// <summary>
    /// Creates the <c>S256</c> code challenge of a code verifier.
    /// </summary>
    private static string CreateCodeChallenge(string codeVerifier)
    {
        Span<byte> verifierBytes = stackalloc byte[MaxVerifierBytes];
        var length = SecureEncoding.ASCII.GetBytes(codeVerifier, verifierBytes);
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(verifierBytes[..length], digest);
        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
    }

    /// <summary>
    /// Reads the issuer member of a connection's options without validating the rest.
    /// </summary>
    private static string? ReadIssuer(JsonElement options) =>
        options.ValueKind == JsonValueKind.Object
            ? OpenIdConnectConnectionOptions.ReadString(
                options,
                OpenIdConnectConnectionOptions.IssuerMember
            )
            : null;
}
