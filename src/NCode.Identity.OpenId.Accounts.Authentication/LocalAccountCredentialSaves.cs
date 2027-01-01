// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Defines how often the save of a changed second-factor credential is tried when other requests change the credential
/// at the same time.
/// </summary>
// See ADR-1222 and ADR-1566.
internal static class LocalAccountCredentialSaves
{
    /// <summary>
    /// The number of attempts in total, each of which reads the credentials again.
    /// </summary>
    public const int MaxAttempts = 3;
}
