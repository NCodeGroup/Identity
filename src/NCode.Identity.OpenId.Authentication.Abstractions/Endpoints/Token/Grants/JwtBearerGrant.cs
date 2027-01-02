// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Authentication.Subject;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;

/// <summary>
/// Represents an OAuth 2.0 JWT bearer grant (<see href="https://datatracker.ietf.org/doc/html/rfc7523">RFC 7523</see>),
/// where a client exchanges an assertion that an upstream provider issued for an access token.
/// </summary>
[PublicAPI]
public readonly record struct JwtBearerGrant
{
    /// <summary>
    /// Gets the <see cref="SubjectAuthentication"/> resolved from the validated assertion: the party the assertion
    /// names as its subject.
    /// </summary>
    public required SubjectAuthentication SubjectAuthentication { get; init; }
}
