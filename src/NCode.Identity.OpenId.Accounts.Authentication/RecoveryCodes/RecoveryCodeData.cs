// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;

/// <summary>
/// Represents the data a set of recovery codes is stored with, which holds no code: the hash of each code that is still
/// unused.
/// </summary>
// See ADR-1567.
internal sealed record RecoveryCodeData(IReadOnlyList<string> Hashes)
{
    /// <summary>
    /// Gets the members of the stored data this version doesn't know, which are written back unchanged.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
