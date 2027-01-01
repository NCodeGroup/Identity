// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Validates the claim mapping of a connection. A strategy that embeds a <see cref="ConnectionClaimMapping"/> in its
/// options calls it from <see cref="IConnectionStrategy.ValidateOptions"/>.
/// </summary>
// See ADR-1564.
[PublicAPI]
public interface IConnectionClaimMappingValidator
{
    /// <summary>
    /// Validates a claim mapping document. A mapping is refused when it has an unknown member or a member of the wrong
    /// type, maps a claim type that the server owns, that is empty or holds white space, that differs from another only
    /// in case or that has no source, or lists a malformed domain.
    /// </summary>
    /// <param name="claimMapping">The value of the <see cref="ConnectionClaimMappingMembers.ClaimMapping"/> member of
    /// the connection's options.</param>
    /// <param name="tenantSettings">The effective settings of the tenant that owns the connection.</param>
    /// <returns>A description of why the mapping is invalid, which names the member, or <see langword="null"/> when it
    /// is valid.</returns>
    string? Validate(JsonElement claimMapping, IReadOnlySettingCollection tenantSettings);
}
