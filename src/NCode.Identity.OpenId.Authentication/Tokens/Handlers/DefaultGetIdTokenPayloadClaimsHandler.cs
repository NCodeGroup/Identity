// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Authentication.Tokens.Commands;
using NCode.Jose;
using NCode.Jose.Algorithms;
using NCode.Jose.Credentials;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Authentication.Tokens.Handlers;

/// <summary>
/// Provides a default implementation for a <see cref="GetIdTokenPayloadClaimsCommand"/> handler that generates the
/// payload claims for an ID token.
/// </summary>
/// <remarks>
/// This handler is responsible for generating protocol claims and any claims derived from the subject are handled by
/// <see cref="DefaultGetIdTokenSubjectClaimsHandler"/>.
/// </remarks>
internal class DefaultGetIdTokenPayloadClaimsHandler(ISessionService sessionService)
    : ICommandHandler<GetIdTokenPayloadClaimsCommand>,
        ISupportMediatorPriority
{
    private ISessionService SessionService { get; } = sessionService;

    /// <inheritdoc />
    public int MediatorPriority => DefaultMediatorPriorities.Low;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        GetIdTokenPayloadClaimsCommand command,
        CancellationToken cancellationToken
    )
    {
        var (openIdContext, openIdClient, tokenContext, _, payloadClaims) = command;
        var (tokenRequest, signingCredentials, _, _) = tokenContext;

        // s_hash
        GenerateStateHash(tokenRequest.State, payloadClaims, signingCredentials);

        // Record that this client received an id token in the session so it is notified on back-channel logout. A
        // non-interactive issuance has no session.
        var sessionId = tokenRequest.SubjectAuthentication?.SessionId;
        if (!string.IsNullOrEmpty(sessionId))
        {
            await SessionService.AddClientAsync(
                openIdContext,
                sessionId,
                openIdClient.ClientId,
                cancellationToken
            );
        }
    }

    private static void GenerateStateHash(
        string? state,
        IDictionary<string, object> payloadClaims,
        JoseSigningCredentials signingCredentials
    )
    {
        if (string.IsNullOrEmpty(state))
        {
            return;
        }

        var hashFunction = signingCredentials.SignatureAlgorithm.GetTokenHashFunction(
            signingCredentials.SecretKey,
            out var hashSizeBytes
        );

        Span<byte> hashBuffer = stackalloc byte[hashSizeBytes];

        // The hash is the base64url encoding of the left-most half of the hash of the ASCII octets of the state, with
        // the hash algorithm of the ID token's 'alg' header parameter, as OIDC Core defines for 'c_hash'.
        payloadClaims[JoseClaimNames.Payload.SHash] = TokenHash.Compute(
            hashFunction,
            state,
            hashBuffer
        );
    }
}
