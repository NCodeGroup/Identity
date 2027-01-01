// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The access of a request to the end user's second factors: the session it acts for, or the response that refuses it.
/// </summary>
/// <param name="Session">The session the request acts for, or <see langword="null"/> when it is refused.</param>
/// <param name="Refusal">The response that refuses the request, or <see langword="null"/> when it is granted.</param>
internal readonly record struct InteractiveSecurityAccess(
    InteractiveSecuritySession? Session,
    IResult? Refusal
)
{
    /// <summary>
    /// Gets a value indicating whether the request may read the end user's second factors.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Session))]
    [MemberNotNullWhen(false, nameof(Refusal))]
    public bool IsGranted => Session is not null;
}
