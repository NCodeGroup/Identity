// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// The <c>oidc</c> connection strategy: a connection that trusts one upstream OpenID provider and signs users in
/// through it with the authorization code flow and PKCE.
/// </summary>
// See ADR-1562, ADR-1563 and ADR-1564.
internal sealed class OpenIdConnectConnectionStrategy(
    IConnectionClaimMappingValidator claimMappingValidator
) : IRedirectConnectionStrategy
{
    private IConnectionClaimMappingValidator ClaimMappingValidator { get; } = claimMappingValidator;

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
    public ValueTask<RedirectSignInStart> BeginAsync(
        RedirectSignInBeginContext context,
        CancellationToken cancellationToken
    ) => throw new NotSupportedException();

    /// <inheritdoc />
    public ValueTask<RedirectSignInResult> CompleteAsync(
        RedirectSignInCompleteContext context,
        CancellationToken cancellationToken
    ) => throw new NotSupportedException();

    private static string? ReadIssuer(JsonElement options) =>
        options.ValueKind == JsonValueKind.Object
        && options.TryGetProperty(OpenIdConnectConnectionOptions.IssuerMember, out var issuer)
        && issuer.ValueKind == JsonValueKind.String
            ? issuer.GetString()
            : null;
}
