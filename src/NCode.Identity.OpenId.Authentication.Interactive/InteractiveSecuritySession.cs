// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The signed-in end user whose second factors a request reads or changes.
/// </summary>
internal sealed record InteractiveSecuritySession
{
    /// <summary>
    /// Gets the context of the request, whose tenant holds the session.
    /// </summary>
    public required OpenIdContext OpenIdContext { get; init; }

    /// <summary>
    /// Gets the principal of the end user.
    /// </summary>
    public required ClaimsPrincipal Principal { get; init; }

    /// <summary>
    /// Gets the identifier of the end user.
    /// </summary>
    public required string SubjectId { get; init; }

    /// <summary>
    /// Gets the identifier of the session.
    /// </summary>
    public required string SessionId { get; init; }

    /// <summary>
    /// Gets the connection the end user signed in through.
    /// </summary>
    public required ResolvedConnection Connection { get; init; }

    /// <summary>
    /// Gets the second factors the end user holds.
    /// </summary>
    public required IReadOnlyList<InteractiveSecondFactorCredential> Credentials { get; init; }
}
