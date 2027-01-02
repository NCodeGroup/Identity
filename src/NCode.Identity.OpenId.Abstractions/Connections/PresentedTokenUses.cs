// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Names the uses a token an upstream provider issued can be presented for, which a connection lists in its
/// <c>presented_tokens</c> option. The vocabulary is open: a grant that accepts a presented token names its own use.
/// </summary>
// See ADR-1565.
[PublicAPI]
public static class PresentedTokenUses
{
    /// <summary>
    /// The token is the <c>subject_token</c> of a token exchange.
    /// </summary>
    public const string SubjectToken = "subject_token";

    /// <summary>
    /// The token is the assertion of the JWT bearer grant.
    /// </summary>
    public const string Assertion = "assertion";
}
