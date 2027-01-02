// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Connections;
using NCode.Identity.OpenId.Authentication.Tokens;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Jwt.Validation;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token.TokenExchange;

/// <summary>
/// Provides the default implementation of <see cref="ISubjectTokenValidator"/>. A token of this authorization server's
/// own issuer, and a token whose issuer cannot be read, is validated through <see cref="IIssuedTokenValidator"/> under
/// the policy for the presented token type: an access token (<c>typ</c> <c>at+jwt</c>) for the <c>access_token</c>
/// type, an ID token for the <c>id_token</c> type, and either of them — never another JWT the server signs, such as a
/// logout token or an introspection response — for the <c>jwt</c> type. A <c>subject_token</c> of another issuer is
/// handed to <see cref="IPresentedTokenValidator"/>, which judges it through a connection that opts in. An
/// <c>actor_token</c> is always judged by the issued-token policy.
/// </summary>
// See ADR-1101 and ADR-1167.
internal class DefaultSubjectTokenValidator(
    IIssuedTokenValidator issuedTokenValidator,
    IPresentedTokenValidator presentedTokenValidator,
    IConnectionStrategyCatalog strategyCatalog
) : ISubjectTokenValidator
{
    private static AccessTokenValidationOptions AccessTokenOptions { get; } = new();

    private IIssuedTokenValidator IssuedTokenValidator { get; } = issuedTokenValidator;

    private IPresentedTokenValidator PresentedTokenValidator { get; } = presentedTokenValidator;

    private IConnectionStrategyCatalog StrategyCatalog { get; } = strategyCatalog;

    /// <inheritdoc />
    public async ValueTask<SubjectTokenValidationResult> ValidateAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string token,
        string tokenTypeIdentifier,
        string? connectionName,
        CancellationToken cancellationToken
    )
    {
        if (!TryReadForeignIssuer(openIdContext, token))
        {
            return await ValidateIssuedAsync(
                openIdContext,
                token,
                tokenTypeIdentifier,
                cancellationToken
            );
        }

        var presentedResult = await PresentedTokenValidator.ValidateAsync(
            openIdContext,
            openIdClient,
            token,
            tokenTypeIdentifier,
            PresentedTokenUses.SubjectToken,
            connectionName,
            cancellationToken
        );
        if (!presentedResult.IsValid)
        {
            // An input token that is invalid for any reason is answered with invalid_request (RFC 8693 §2.2.2).
            var invalidTokenError = openIdContext
                .ErrorFactory.InvalidRequest("The presented token is invalid, expired, or revoked.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
            return SubjectTokenValidationResult.Fail(invalidTokenError);
        }

        return SubjectTokenValidationResult.Presented(
            presentedResult.Connection,
            presentedResult.Principal,
            presentedResult.Payload,
            tokenTypeIdentifier
        );
    }

    /// <inheritdoc />
    public ValueTask<SubjectTokenValidationResult> ValidateActorAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string token,
        string tokenTypeIdentifier,
        CancellationToken cancellationToken
    ) => ValidateIssuedAsync(openIdContext, token, tokenTypeIdentifier, cancellationToken);

    /// <summary>
    /// Determines whether a presented-token strategy reads an issuer from the token that is not the tenant's.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> whose tenant's issuer the token is compared
    /// with.</param>
    /// <param name="token">The subject token, whose issuer is read without verifying it.</param>
    /// <returns><see langword="true"/> to send the token to the presented-token validator, or <see langword="false"/>
    /// to validate it under the issued-token policy.</returns>
    private bool TryReadForeignIssuer(OpenIdContext openIdContext, string token) =>
        PresentedSubjects.TryReadUnverifiedIssuer(StrategyCatalog.Strategies, token, out var issuer)
        && !string.Equals(issuer, openIdContext.Tenant.Issuer, StringComparison.Ordinal);

    /// <summary>
    /// Validates a token under the issued-token policy, which accepts a token of the tenant's issuer and refuses any
    /// other, including a token whose issuer cannot be read.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> whose tenant's issuer the policy requires.</param>
    /// <param name="token">The token to validate.</param>
    /// <param name="tokenTypeIdentifier">The RFC 8693 token type identifier that the token claims.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The <see cref="SubjectTokenValidationResult"/> of the validation.</returns>
    private async ValueTask<SubjectTokenValidationResult> ValidateIssuedAsync(
        OpenIdContext openIdContext,
        string token,
        string tokenTypeIdentifier,
        CancellationToken cancellationToken
    )
    {
        var errorFactory = openIdContext.ErrorFactory;

        // No audience constraint here: the requester-entitlement rule (RFC 8693) is enforced by the grant handler after
        // validation, which is a token-exchange-specific policy rather than a check of the token itself.
        JwtValidationResult validateResult;
        if (IsTokenType(tokenTypeIdentifier, OpenIdProtocol.TokenTypeIdentifiers.AccessToken))
        {
            validateResult = await ValidateAccessTokenAsync(
                openIdContext,
                token,
                cancellationToken
            );
        }
        else if (IsTokenType(tokenTypeIdentifier, OpenIdProtocol.TokenTypeIdentifiers.IdToken))
        {
            validateResult = await IssuedTokenValidator.ValidateIdTokenAsync(
                openIdContext,
                token,
                cancellationToken
            );
        }
        else if (IsTokenType(tokenTypeIdentifier, OpenIdProtocol.TokenTypeIdentifiers.Jwt))
        {
            // The two policies require different 'typ' values, so at most one of them accepts a token.
            validateResult = await ValidateAccessTokenAsync(
                openIdContext,
                token,
                cancellationToken
            );
            if (!validateResult.IsValid)
            {
                validateResult = await IssuedTokenValidator.ValidateIdTokenAsync(
                    openIdContext,
                    token,
                    cancellationToken
                );
            }
        }
        else
        {
            var unsupportedTokenTypeError = errorFactory
                .InvalidRequest(
                    $"The token type '{tokenTypeIdentifier}' is not supported by this authorization server."
                )
                .WithStatusCode(StatusCodes.Status400BadRequest);
            return SubjectTokenValidationResult.Fail(unsupportedTokenTypeError);
        }

        // An input token that is invalid for any reason is answered with invalid_request (RFC 8693 §2.2.2).
        if (!validateResult.IsValid)
        {
            var invalidTokenError = errorFactory
                .InvalidRequest("The presented token is invalid, expired, or revoked.")
                .WithStatusCode(StatusCodes.Status400BadRequest);
            return SubjectTokenValidationResult.Fail(invalidTokenError);
        }

        var claimsIdentity = await validateResult.GetClaimsIdentityAsync(cancellationToken);
        var principal = new ClaimsPrincipal(claimsIdentity);

        return SubjectTokenValidationResult.Success(
            principal,
            validateResult.DecodedJwt.Payload,
            tokenTypeIdentifier
        );
    }

    private async ValueTask<JwtValidationResult> ValidateAccessTokenAsync(
        OpenIdContext openIdContext,
        string token,
        CancellationToken cancellationToken
    ) =>
        await IssuedTokenValidator.ValidateAccessTokenAsync(
            openIdContext,
            token,
            AccessTokenOptions,
            cancellationToken
        );

    private static bool IsTokenType(string tokenTypeIdentifier, string expected) =>
        string.Equals(tokenTypeIdentifier, expected, StringComparison.Ordinal);
}
