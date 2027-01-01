// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Claims;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Jose;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the default implementation of <see cref="IUpstreamPrincipalFactory"/>.
/// </summary>
// See ADR-1564.
internal class DefaultUpstreamPrincipalFactory(
    IConnectionClaimMapper claimMapper,
    IServerOwnedClaimTypeCatalog serverOwnedClaimTypeCatalog,
    IAuthenticationContextReferenceResolver authenticationContextReferenceResolver,
    TimeProvider timeProvider
) : IUpstreamPrincipalFactory
{
    private IConnectionClaimMapper ClaimMapper { get; } = claimMapper;
    private IServerOwnedClaimTypeCatalog ServerOwnedClaimTypeCatalog { get; } =
        serverOwnedClaimTypeCatalog;
    private IAuthenticationContextReferenceResolver AuthenticationContextReferenceResolver { get; } =
        authenticationContextReferenceResolver;
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async ValueTask<ClaimsPrincipal> CreateAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        UpstreamIdentity upstreamIdentity,
        string authenticationType,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(openIdContext);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(upstreamIdentity);
        ArgumentException.ThrowIfNullOrEmpty(upstreamIdentity.Subject);

        // The server's own claims come first, so a reader that takes the first claim of a type takes the server's.
        var claims = CreateServerClaims(openIdContext, connection, upstreamIdentity);
        await AddAuthenticationClaimsAsync(claims, connection, upstreamIdentity, cancellationToken);
        AddMappedClaims(claims, connection, upstreamIdentity);

        var identity = new ClaimsIdentity(claims, authenticationType);
        return new ClaimsPrincipal(identity);
    }

    /// <summary>
    /// Creates the claims that name the subject, the connection, the tenant and the time of the authentication.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant owns the connection.</param>
    /// <param name="connection">The connection whose provider authenticated the user.</param>
    /// <param name="upstreamIdentity">What the provider asserted.</param>
    /// <returns>The claims, to which the caller adds the others.</returns>
    private List<Claim> CreateServerClaims(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        UpstreamIdentity upstreamIdentity
    )
    {
        var subjectClaimType = connection
            .Settings.GetValue(OpenIdSettingKeys.SubjectClaimTypes)
            .First();

        // A provider whose clock runs ahead never makes an authentication look newer than it is.
        var now = TimeProvider.GetUtcNow();
        var authTime =
            upstreamIdentity.AuthenticationTime is { } asserted && asserted < now ? asserted : now;
        var authTimeValue = authTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        return
        [
            new Claim(subjectClaimType, upstreamIdentity.Subject),
            new Claim(ConnectionClaimTypes.Connection, connection.ConnectionId),
            new Claim(JoseClaimNames.Payload.Idp, connection.Name),
            new Claim(JoseClaimNames.Payload.Tid, openIdContext.Tenant.TenantId),
            new Claim(JoseClaimNames.Payload.AuthTime, authTimeValue, ClaimValueTypes.Integer64),
        ];
    }

    /// <summary>
    /// Adds the <c>amr</c> claims of the provider's authentication methods, when the connection trusts them, and the
    /// <c>acr</c> claim the server resolves from them.
    /// </summary>
    /// <param name="claims">The claims to add to.</param>
    /// <param name="connection">The connection whose provider authenticated the user.</param>
    /// <param name="upstreamIdentity">What the provider asserted.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the claims are added.</returns>
    private async ValueTask AddAuthenticationClaimsAsync(
        List<Claim> claims,
        ResolvedConnection connection,
        UpstreamIdentity upstreamIdentity,
        CancellationToken cancellationToken
    )
    {
        // The default resolver answers a multi-factor acr for a method named 'mfa', so methods nobody vouched for never
        // reach it.
        var authenticationMethods = upstreamIdentity.ClaimMapping.TrustAuthenticationMethods
            ? upstreamIdentity.AuthenticationMethods
            : [];
        var methodClaims = authenticationMethods.Select(method => new Claim(
            JoseClaimNames.Payload.Amr,
            method
        ));
        claims.AddRange(methodClaims);

        var acrRequest = new AuthenticationContextReferenceRequest
        {
            AuthenticationMethods = authenticationMethods,
            IdentityProvider = connection.Name,
            Settings = connection.Settings,
        };
        var acr = await AuthenticationContextReferenceResolver.ResolveAsync(
            acrRequest,
            cancellationToken
        );
        if (!string.IsNullOrEmpty(acr))
        {
            var acrClaim = new Claim(JoseClaimNames.Payload.Acr, acr);
            claims.Add(acrClaim);
        }
    }

    /// <summary>
    /// Adds the claims the connection's mapping lists, except those the server owns, and the <c>email_verified</c>
    /// claim beside a mapped email address.
    /// </summary>
    /// <param name="claims">The claims to add to.</param>
    /// <param name="connection">The connection whose provider authenticated the user.</param>
    /// <param name="upstreamIdentity">What the provider asserted.</param>
    private void AddMappedClaims(
        List<Claim> claims,
        ResolvedConnection connection,
        UpstreamIdentity upstreamIdentity
    )
    {
        var mapped = ClaimMapper.Map(upstreamIdentity);
        var hasEmail = false;
        foreach (var claim in mapped.Claims)
        {
            // A stored mapping is judged only when it is written, and a strategy's default never is, so either can name
            // a claim type the server owns, such as one a package registers or one of the tenant's subject claim types.
            if (ServerOwnedClaimTypeCatalog.IsServerOwned(claim.Type, connection.Settings))
            {
                continue;
            }

            claims.Add(claim);
            hasEmail |= string.Equals(
                claim.Type,
                JoseClaimNames.Payload.Email,
                StringComparison.OrdinalIgnoreCase
            );
        }

        if (hasEmail)
        {
            var emailVerifiedClaim = new Claim(
                JoseClaimNames.Payload.EmailVerified,
                mapped.IsEmailVerified ? "true" : "false",
                ClaimValueTypes.Boolean
            );
            claims.Add(emailVerifiedClaim);
        }
    }
}
