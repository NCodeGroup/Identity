// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the reasons a connection's strategy refuses a presented token, the vocabulary of its log. The vocabulary is
/// open.
/// </summary>
// See ADR-1565.
[PublicAPI]
public static class PresentedTokenFailureReasons
{
    /// <summary>
    /// The token's signature cannot be verified with the provider's keys.
    /// </summary>
    public const string InvalidSignature = "invalid_signature";

    /// <summary>
    /// The token is malformed, expired, not yet valid or names another issuer or audience, or the strategy gave no
    /// reason of its own.
    /// </summary>
    public const string InvalidToken = "invalid_token";

    /// <summary>
    /// The provider's metadata or keys cannot be read.
    /// </summary>
    public const string ProviderUnavailable = "provider_unavailable";
}
