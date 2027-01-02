// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token.TokenExchange;

/// <summary>
/// Validates a <c>subject_token</c> or <c>actor_token</c> presented to an OAuth 2.0 Token Exchange
/// (<see href="https://datatracker.ietf.org/doc/html/rfc8693">RFC 8693</see>) and resolves it to a
/// <see cref="System.Security.Claims.ClaimsPrincipal"/>.
/// </summary>
/// <remarks>
/// This is the trust-boundary seam for token exchange. A subject token of the tenant's own issuer is judged by the
/// issued-token policy, and any other by <c>IPresentedTokenValidator</c> through a connection that opts in. An actor
/// token is always the tenant's own.
/// </remarks>
[PublicAPI]
public interface ISubjectTokenValidator
{
    /// <summary>
    /// Validates the presented <c>subject_token</c> and resolves it to a
    /// <see cref="System.Security.Claims.ClaimsPrincipal"/>.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current HTTP request.</param>
    /// <param name="openIdClient">The <see cref="OpenIdClient"/> making the token-exchange request.</param>
    /// <param name="token">The encoded token value to validate.</param>
    /// <param name="tokenTypeIdentifier">The RFC 8693 token type identifier that describes
    /// <paramref name="token"/>.</param>
    /// <param name="connectionName">The <c>connection</c> parameter of the request, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="SubjectTokenValidationResult"/>.</returns>
    ValueTask<SubjectTokenValidationResult> ValidateAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string token,
        string tokenTypeIdentifier,
        string? connectionName,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Validates the presented <c>actor_token</c>, which the tenant's issued-token policy alone judges, and resolves it
    /// to a <see cref="System.Security.Claims.ClaimsPrincipal"/>.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current HTTP request.</param>
    /// <param name="openIdClient">The <see cref="OpenIdClient"/> making the token-exchange request.</param>
    /// <param name="token">The encoded token value to validate.</param>
    /// <param name="tokenTypeIdentifier">The RFC 8693 token type identifier that describes
    /// <paramref name="token"/>.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>A <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// <see cref="SubjectTokenValidationResult"/>.</returns>
    ValueTask<SubjectTokenValidationResult> ValidateActorAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string token,
        string tokenTypeIdentifier,
        CancellationToken cancellationToken
    );
}
