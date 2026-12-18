// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Platform;

/// <summary>
/// Holds what a refresh of the platform's persisted settings reads and updates: the environment whose serializer
/// options expand the stored document, and the persisted platform whose settings row the refresh replaces when it
/// changed.
/// </summary>
/// <param name="OpenIdEnvironment">The environment whose JSON serializer options expand the stored document.</param>
/// <param name="PersistedPlatform">The persisted platform that holds the settings row the last refresh read.</param>
internal readonly record struct PlatformSettingsRefreshState(
    OpenIdEnvironment OpenIdEnvironment,
    PersistedPlatform PersistedPlatform
);
