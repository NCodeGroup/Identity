// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.Secrets.Persistence;

/// <summary>
/// Contains constants for the values of <see cref="PersistedSecret.ManagedBy"/> this family writes: the components that
/// manage a stored secret's lifecycle on their own. An open vocabulary: a package that provisions and retires secrets
/// of its own names itself. A secret with no manager keeps the lifecycle its creator gave it.
/// </summary>
// See ADR-1404 and ADR-1556.
[PublicAPI]
[ExcludeFromCodeCoverage]
public static class SecretManagers
{
    /// <summary>
    /// The rollover of the keys the server provisions for a tenant: it generates a key, generates its successor ahead
    /// of its retirement, retires it when the tenant's settings do not use its algorithm or choose another custody,
    /// extends its expiry when the retirement grace is raised, and removes it once it has expired.
    /// </summary>
    public const string TenantKeyRollover = "tenant_key_rollover";

    /// <summary>
    /// The key rolls over as itself, because its creator opted it in: a successor of its type, size, curve,
    /// algorithm, use and custody is generated ahead of its retirement and published for the activation delay, its
    /// expiry moves later when the retirement grace is raised, and it is removed once it has expired. It is never
    /// retired for an algorithm its owner's settings do not use or for a change of custody, because its creator chose
    /// both.
    /// </summary>
    public const string KeyRollover = "key_rollover";
}
