// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using NCode.Buffers;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// The <c>oidc</c> connection strategy: a connection that trusts one upstream OpenID provider and signs users in
/// through it with the authorization code flow and PKCE.
/// </summary>
// See ADR-1562, ADR-1563 and ADR-1564.
internal sealed class OpenIdConnectConnectionStrategy(
    IConnectionClaimMappingValidator claimMappingValidator,
    OpenIdConnectProvider provider,
    TimeProvider timeProvider
) : IRedirectConnectionStrategy
{
    private const int RandomSizeBytes = 32;
    private const int MaxVerifierBytes = 64;

    private IConnectionClaimMappingValidator ClaimMappingValidator { get; } = claimMappingValidator;

    private OpenIdConnectProvider Provider { get; } = provider;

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
    public ValueTask<RedirectSignInResult> CompleteAsync(
        RedirectSignInCompleteContext context,
        CancellationToken cancellationToken
    ) => throw new NotSupportedException();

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
