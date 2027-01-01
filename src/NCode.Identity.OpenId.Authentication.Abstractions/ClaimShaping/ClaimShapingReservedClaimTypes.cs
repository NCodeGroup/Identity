// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Connections;
using NCode.Jose;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Provides the claim types that bind a token to its issuer, subject, audience, client, session, authentication,
/// connection and actor, and that no claim shaper can change.
/// </summary>
// See ADR-1570.
[PublicAPI]
public static class ClaimShapingReservedClaimTypes
{
    /// <summary>
    /// Gets the claim types that a claim shaper can neither set, add nor remove.
    /// </summary>
    public static IReadOnlySet<string> All { get; } =
        new[]
        {
            JoseClaimNames.Payload.Iss,
            JoseClaimNames.Payload.Sub,
            JoseClaimNames.Payload.Aud,
            JoseClaimNames.Payload.Exp,
            JoseClaimNames.Payload.Nbf,
            JoseClaimNames.Payload.Iat,
            JoseClaimNames.Payload.Jti,
            JoseClaimNames.Payload.ClientId,
            JoseClaimNames.Payload.Cnf,
            JoseClaimNames.Payload.Sid,
            JoseClaimNames.Payload.Scope,
            JoseClaimNames.Payload.Tid,
            JoseClaimNames.Payload.AuthTime,
            JoseClaimNames.Payload.Acr,
            JoseClaimNames.Payload.Amr,
            JoseClaimNames.Payload.Nonce,
            JoseClaimNames.Payload.Azp,
            JoseClaimNames.Payload.AtHash,
            JoseClaimNames.Payload.CHash,
            JoseClaimNames.Payload.SHash,
            // The actor of a delegation, without which the token reads as an impersonation.
            JoseClaimNames.Payload.Act,
            // The connection the subject signed in through, and the descent from a token an upstream provider issued.
            JoseClaimNames.Payload.Idp,
            ConnectionClaimTypes.Connection,
            ConnectionClaimTypes.Presented,
        }.ToFrozenSet(StringComparer.Ordinal);
}
