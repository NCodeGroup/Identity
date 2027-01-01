// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Jose.Json;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Builds a <see cref="PersistedConnection"/> for tests. Each property holds a value a test may care about and defaults
/// to the most common fixture value; <see cref="Build"/> copies the tenant and connection identifiers into the nested
/// settings and secrets documents, whose concurrency tokens come from <see cref="SettingsConcurrencyToken"/> and
/// <see cref="SecretsConcurrencyToken"/>. <see cref="BuildSettings"/> and <see cref="BuildSecrets"/> build those
/// documents alone, <see cref="BuildSignInProjection"/> builds the projection that a resolved connection carries,
/// <see cref="BuildSummaryProjection"/> builds the one that a list of connections answers, and
/// <see cref="BuildConfigurationProjection"/> builds the one that a configuration export reads.
/// </summary>
[ExcludeFromCodeCoverage]
public sealed record PersistedConnectionBuilder
{
    /// <summary>
    /// Gets the identifier of the tenant that owns the connection. Defaults to <c>tenant-1</c>.
    /// </summary>
    public string TenantId { get; init; } = "tenant-1";

    /// <summary>
    /// Gets the connection's identifier. Defaults to <c>connection-1</c>.
    /// </summary>
    public string ConnectionId { get; init; } = "connection-1";

    /// <summary>
    /// Gets the name of the connection. Defaults to <c>local</c>.
    /// </summary>
    public string Name { get; init; } = "local";

    /// <summary>
    /// Gets the name of the connection's strategy. Defaults to <c>local</c>.
    /// </summary>
    public string Strategy { get; init; } = "local";

    /// <summary>
    /// Gets the name that the sign-in picker shows. Defaults to <c>Username and password</c>.
    /// </summary>
    public string DisplayName { get; init; } = "Username and password";

    /// <summary>
    /// Gets a value indicating whether the connection is system-owned. Defaults to <see langword="false"/>.
    /// </summary>
    public bool IsSystem { get; init; }

    /// <summary>
    /// Gets a value indicating whether the connection is enabled. Defaults to <see langword="true"/>.
    /// </summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>
    /// Gets the options document of the connection. Defaults to the options of a <c>local</c> connection of the
    /// <c>default</c> store.
    /// </summary>
    public JsonElement Options { get; init; } = JsonElement.Parse("""{"store":"default"}""");

    /// <summary>
    /// Gets the concurrency token of the connection. Defaults to an empty string.
    /// </summary>
    public string ConcurrencyToken { get; init; } = string.Empty;

    /// <summary>
    /// Gets the concurrency token of the connection's settings document. Defaults to an empty string.
    /// </summary>
    public string SettingsConcurrencyToken { get; init; } = string.Empty;

    /// <summary>
    /// Gets the concurrency token of the connection's secrets document. Defaults to an empty string.
    /// </summary>
    public string SecretsConcurrencyToken { get; init; } = string.Empty;

    /// <summary>
    /// Gets the value of the connection's settings document. Defaults to an empty JSON object.
    /// </summary>
    public JsonElement Settings { get; init; } = JsonElements.EmptyObject;

    /// <summary>
    /// Gets the secrets of the connection. Defaults to an empty collection.
    /// </summary>
    public IReadOnlyCollection<PersistedSecret> Secrets { get; init; } = [];

    /// <summary>
    /// Builds the connection's <see cref="PersistedConnectionSettings"/> alone.
    /// </summary>
    /// <returns>
    /// A new <see cref="PersistedConnectionSettings"/> that carries the tenant and connection identifiers,
    /// <see cref="SettingsConcurrencyToken"/> and <see cref="Settings"/>.
    /// </returns>
    public PersistedConnectionSettings BuildSettings() =>
        new()
        {
            TenantId = TenantId,
            ConnectionId = ConnectionId,
            ConcurrencyToken = SettingsConcurrencyToken,
            Value = Settings,
        };

    /// <summary>
    /// Builds the connection's <see cref="PersistedConnectionSecrets"/> alone.
    /// </summary>
    /// <returns>
    /// A new <see cref="PersistedConnectionSecrets"/> that carries the tenant and connection identifiers,
    /// <see cref="SecretsConcurrencyToken"/> and a copy of <see cref="Secrets"/>.
    /// </returns>
    public PersistedConnectionSecrets BuildSecrets() =>
        new()
        {
            TenantId = TenantId,
            ConnectionId = ConnectionId,
            ConcurrencyToken = SecretsConcurrencyToken,
            Value = [.. Secrets],
        };

    /// <summary>
    /// Builds the connection's <see cref="ConnectionSignInProjection"/> alone.
    /// </summary>
    /// <returns>
    /// A new <see cref="ConnectionSignInProjection"/> that carries the members a sign-in reads and none of the
    /// connection's <see cref="Secrets"/>.
    /// </returns>
    public ConnectionSignInProjection BuildSignInProjection() =>
        new()
        {
            TenantId = TenantId,
            ConnectionId = ConnectionId,
            Name = Name,
            Strategy = Strategy,
            DisplayName = DisplayName,
            IsEnabled = IsEnabled,
            Options = Options,
            Settings = Settings,
        };

    /// <summary>
    /// Builds the connection's <see cref="ConnectionSummaryProjection"/> alone.
    /// </summary>
    /// <returns>
    /// A new <see cref="ConnectionSummaryProjection"/> that carries the members a list of connections reads and neither
    /// the connection's <see cref="Settings"/> nor its <see cref="Secrets"/>.
    /// </returns>
    public ConnectionSummaryProjection BuildSummaryProjection() =>
        new()
        {
            TenantId = TenantId,
            ConnectionId = ConnectionId,
            ConcurrencyToken = ConcurrencyToken,
            Name = Name,
            Strategy = Strategy,
            DisplayName = DisplayName,
            IsSystem = IsSystem,
            IsEnabled = IsEnabled,
            Options = Options,
        };

    /// <summary>
    /// Builds the connection's <see cref="ConnectionConfigurationProjection"/> alone.
    /// </summary>
    /// <returns>
    /// A new <see cref="ConnectionConfigurationProjection"/> that carries the connection's <see cref="Options"/> and
    /// <see cref="Settings"/> and none of its <see cref="Secrets"/>.
    /// </returns>
    public ConnectionConfigurationProjection BuildConfigurationProjection() =>
        new()
        {
            Name = Name,
            Strategy = Strategy,
            DisplayName = DisplayName,
            IsEnabled = IsEnabled,
            Options = Options,
            Settings = Settings,
        };

    /// <summary>
    /// Builds the <see cref="PersistedConnection"/>.
    /// </summary>
    /// <returns>
    /// A new <see cref="PersistedConnection"/> whose settings and secrets come from <see cref="BuildSettings"/> and
    /// <see cref="BuildSecrets"/>.
    /// </returns>
    public PersistedConnection Build() =>
        new()
        {
            TenantId = TenantId,
            ConnectionId = ConnectionId,
            ConcurrencyToken = ConcurrencyToken,
            Name = Name,
            Strategy = Strategy,
            DisplayName = DisplayName,
            IsSystem = IsSystem,
            IsEnabled = IsEnabled,
            Options = Options,
            Settings = BuildSettings(),
            Secrets = BuildSecrets(),
        };
}
