// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;

/// <summary>
/// Represents the data a set of recovery codes is stored with, which holds no code: the hash of each code that is
/// still unused.
/// </summary>
// See ADR-1567.
internal sealed record RecoveryCodeData(IReadOnlyList<string> Hashes);
