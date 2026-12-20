// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Settings;
using NCode.Jose.Time;
using NCode.Jwt.Issuance;
using NCode.Jwt.Profiles;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Authorization.Results;

/// <summary>
/// Delivers a JWT-secured authorization response (JARM): the response parameters travel as the claims of one JWT —
/// issued by the tenant, addressed to the client, short-lived, signed with the client's
/// <c>authorization_signed_response_alg</c>, and encrypted when the client registers an encryption algorithm — in the
/// single <c>response</c> parameter of the derived response mode; NCode.Jose's authorization response builder writes
/// its claims. An error response is secured the same way. The credentials are the ones selected when the delivery was
/// derived, before the user signed in, and travel on <see cref="AuthorizationResponseDelivery.SecuringCredentials"/>;
/// this handler selects none.
/// </summary>
// See ADR-1201.
internal abstract class JwtAuthorizationResponseModeHandler(
    TimeProvider timeProvider,
    IJwtIssuer jwtIssuer
) : IAuthorizationResponseModeHandler
{
    private TimeProvider TimeProvider { get; } = timeProvider;

    private IJwtIssuer JwtIssuer { get; } = jwtIssuer;

    public abstract string ResponseMode { get; }

    public abstract string SecuredResponseMode { get; }

    public abstract bool DeliversInQuery { get; }

    public async ValueTask ExecuteAsync(
        HttpContext httpContext,
        AuthorizationResult result,
        IOpenIdMessageResponse message,
        CancellationToken cancellationToken
    )
    {
        var openIdContext = result.OpenIdContext;
        var openIdClient = result.OpenIdClient;

        var credentials =
            result.Delivery.SecuringCredentials
            ?? throw new InvalidOperationException(
                "A JWT-secured response is written only for a delivery that carries the credentials selected when it was derived."
            );

        var signingCredentials =
            credentials.SigningCredentials
            ?? throw new InvalidOperationException(
                "The credentials selected for a JWT-secured response always sign it."
            );

        // JARM §2.1: 'iss', 'aud', and 'exp' plus every response parameter. The issuer travels as the JWT's own 'iss'
        // claim, so the RFC 9207 'iss' response parameter is not repeated.
        var claims = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, values) in AuthorizationResponseWriter.GetParameters(message))
        {
            if (name == OpenIdProtocol.Parameters.IssuerShort || values.Count == 0)
                continue;

            claims[name] = values.Count == 1 ? values.ToString() : values.ToArray();
        }

        var issuedAt = TimeProvider.GetUtcNowWithPrecisionInSeconds();
        var lifetime = openIdClient.Settings.GetValue(
            OpenIdSettingKeys.AuthorizationResponseLifetime
        );
        var responseBuilder = new AuthorizationResponseBuilder(
            signingCredentials,
            openIdContext.Tenant.Issuer,
            openIdClient.ClientId,
            issuedAt,
            claims
        )
        {
            Lifetime = lifetime,
            EncryptionCredentials = credentials.EncryptionCredentials,
        };
        var parameters = responseBuilder.Build();

        var responseJwt = await JwtIssuer.IssueAsync(parameters, cancellationToken);

        var responseValues = new StringValues(responseJwt);
        var responseParameter = KeyValuePair.Create(
            OpenIdProtocol.Parameters.Response,
            responseValues
        );

        await WriteAsync(
            httpContext.Response,
            result.Delivery.RedirectUri,
            [responseParameter],
            cancellationToken
        );
    }

    /// <summary>
    /// Writes the <c>response</c> parameter in the response mode this JWT form derives from.
    /// </summary>
    protected abstract ValueTask WriteAsync(
        HttpResponse httpResponse,
        string redirectUri,
        IReadOnlyCollection<KeyValuePair<string, StringValues>> parameters,
        CancellationToken cancellationToken
    );
}
