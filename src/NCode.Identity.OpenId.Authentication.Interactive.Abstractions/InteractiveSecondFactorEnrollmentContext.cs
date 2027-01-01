// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes the request that enrolls a second factor: the end user, the connection they signed in through, what the
/// enrollment is bound to and the locale that words anything the kind sends.
/// </summary>
// See ADR-1566.
[PublicAPI]
public sealed class InteractiveSecondFactorEnrollmentContext
{
    /// <summary>
    /// Gets the resolved <see cref="Contexts.OpenIdContext"/> whose tenant scopes the account lookup.
    /// </summary>
    public required OpenIdContext OpenIdContext { get; init; }

    /// <summary>
    /// Gets the <see cref="ResolvedConnection"/> that the end user signed in through.
    /// </summary>
    public required ResolvedConnection Connection { get; init; }

    /// <summary>
    /// Gets the <see cref="ClaimsPrincipal"/> of the end user.
    /// </summary>
    public required ClaimsPrincipal Principal { get; init; }

    /// <summary>
    /// Gets the identifier of the session that the enrollment is bound to. An enrollment that one session began is
    /// neither shown nor confirmed under another.
    /// </summary>
    public required string BindingId { get; init; }

    /// <summary>
    /// Gets the <see cref="InteractiveLocale"/> whose messages word anything the kind sends.
    /// </summary>
    public required InteractiveLocale Locale { get; init; }
}
