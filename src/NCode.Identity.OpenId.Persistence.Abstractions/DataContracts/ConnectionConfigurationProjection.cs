// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of a connection's configuration for a reader that copies connections without their
/// credentials. It has no member for the connection's secrets, so a holder can't mistake it for a connection that owns
/// none.
/// </summary>
// See ADR-1080 and ADR-1563.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ConnectionConfigurationProjection
{
    /// <summary>
    /// Gets the connection's name, which is unique within its tenant.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.ConnectionName)]
    public required string Name { get; init; }

    /// <summary>
    /// Gets the name of the connection's strategy.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.ConnectionStrategy)]
    public required string Strategy { get; init; }

    /// <summary>
    /// Gets the name that the sign-in picker shows for the connection.
    /// </summary>
    [MaxLength(OpenIdMaxLengths.DisplayName)]
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets a value indicating whether the connection is enabled.
    /// </summary>
    public required bool IsEnabled { get; init; }

    /// <summary>
    /// Gets the options document of the connection's strategy: a JSON object.
    /// </summary>
    public required JsonElement Options { get; init; }

    /// <summary>
    /// Gets the connection's own settings document: a JSON object, which is empty when the connection has no settings.
    /// </summary>
    public required JsonElement Settings { get; init; }
}
