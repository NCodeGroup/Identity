// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Accounts.DataContracts;

/// <summary>
/// Contains the limits of a local account's second-factor credentials.
/// </summary>
// See ADR-1567.
[PublicAPI]
[ExcludeFromCodeCoverage]
public static class LocalAccountCredentialLimits
{
    /// <summary>
    /// Specifies the count of consecutive failures at which a credential is suspended: a credential whose count reaches
    /// it judges no response until it is removed or replaced.
    /// </summary>
    public const int SuspendedFailureCount = 100;
}
