// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Connections;

/// <summary>
/// Validates a token presented to this server, such as the <c>subject_token</c> of a token exchange or the assertion of
/// the JWT bearer grant, that a connection's provider issued, and resolves it to the connection and the principal the
/// token asserts.
/// </summary>
// See ADR-1565.
[PublicAPI]
public interface IPresentedTokenValidator
{
    /// <summary>
    /// Selects the connection that issued a token and validates the token for a use.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current HTTP request.</param>
    /// <param name="openIdClient">The <see cref="OpenIdClient"/> that presents the token.</param>
    /// <param name="token">The encoded token.</param>
    /// <param name="tokenTypeIdentifier">The RFC 8693 token type identifier that describes
    /// <paramref name="token"/>.</param>
    /// <param name="use">The use the token is presented for, such as
    /// <see cref="PresentedTokenUses.SubjectToken"/>.</param>
    /// <param name="connectionName">The name of the connection that issued the token, or <see langword="null"/> to
    /// select it from the token's issuer.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The <see cref="PresentedTokenValidationResult"/> of the token.</returns>
    ValueTask<PresentedTokenValidationResult> ValidateAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string token,
        string tokenTypeIdentifier,
        string use,
        string? connectionName,
        CancellationToken cancellationToken
    );
}
