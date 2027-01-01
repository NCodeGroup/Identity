// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Microsoft.Extensions.Primitives;
using NCode.Identity.OpenId.Principals;
using NCode.Jose;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the <see cref="ServerOwnedClaimType"/> of each claim type that the server states itself: the subject, the
/// envelope of a token, the connection, the tenant and the session, the authentication, delegation, the verification of
/// an email address or a phone number, and the principal's metadata.
/// </summary>
// See ADR-1564.
internal class DefaultServerOwnedClaimTypeDataSource : ICollectionDataSource<ServerOwnedClaimType>
{
    private const string Events = "events";

    private static ImmutableArray<string> Names { get; } =
    [
        JoseClaimNames.Payload.Sub,
        // The issuer of a token and its envelope.
        JoseClaimNames.Payload.Iss,
        JoseClaimNames.Payload.Aud,
        JoseClaimNames.Payload.Azp,
        JoseClaimNames.Payload.ClientId,
        JoseClaimNames.Payload.Exp,
        JoseClaimNames.Payload.Nbf,
        JoseClaimNames.Payload.Iat,
        JoseClaimNames.Payload.Jti,
        JoseClaimNames.Payload.Nonce,
        JoseClaimNames.Payload.Scope,
        JoseClaimNames.Payload.Cnf,
        JoseClaimNames.Payload.AtHash,
        JoseClaimNames.Payload.CHash,
        JoseClaimNames.Payload.SHash,
        Events,
        JoseClaimNames.Header.Typ,
        // The connection, the tenant and the session.
        JoseClaimNames.Payload.Idp,
        ConnectionClaimTypes.Connection,
        JoseClaimNames.Payload.Tid,
        JoseClaimNames.Payload.Sid,
        // The authentication.
        JoseClaimNames.Payload.AuthTime,
        JoseClaimNames.Payload.Amr,
        JoseClaimNames.Payload.Acr,
        // Delegation, and the descent of a token from one an upstream provider issued.
        JoseClaimNames.Payload.Act,
        JoseClaimNames.Payload.MayAct,
        ConnectionClaimTypes.Presented,
        // The verification of an email address, which a local account records in a field of its own.
        JoseClaimNames.Payload.EmailVerified,
        // The principal's metadata.
        SubjectMetadataClaimTypes.ProfileMetadata,
        SubjectMetadataClaimTypes.SystemMetadata,
    ];

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<ServerOwnedClaimType> Collection
    {
        get
        {
            foreach (var name in Names)
            {
                yield return new ServerOwnedClaimType { Name = name };
            }

            // The verification of a phone number, which a local account records as one of its claims.
            yield return new ServerOwnedClaimType
            {
                Name = JoseClaimNames.Payload.PhoneNumberVerified,
                CanLocalAccountHold = true,
            };
        }
    }
}
