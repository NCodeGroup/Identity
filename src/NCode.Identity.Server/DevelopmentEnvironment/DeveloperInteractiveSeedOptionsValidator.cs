// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Identity.OpenId.Tenants;

namespace NCode.Identity.Server.DevelopmentEnvironment;

/// <summary>
/// Validates <see cref="DeveloperInteractiveSeedOptions"/> when there is something to seed: the section must name the
/// one tenant to seed, and when it seeds the administrator, that tenant must be the control-plane tenant, where the
/// administrator's platform role assignment is read. Without a tenant, every tenant — including each one created at
/// runtime — would receive a well-known administrator.
/// </summary>
// See ADR-1137 (fail at startup), ADR-1166 (a seeder that names a tenant seeds exactly that tenant) and ADR-1417.
internal sealed class DeveloperInteractiveSeedOptionsValidator(ITenantResolver tenantResolver)
    : IValidateOptions<DeveloperInteractiveSeedOptions>
{
    private ITenantResolver TenantResolver { get; } = tenantResolver;

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, DeveloperInteractiveSeedOptions options)
    {
        var hasSeedData =
            options.SpaClients.Count > 0 || options.BffClients.Count > 0 || options.SeedAdminUser;
        if (!hasSeedData)
            return ValidateOptionsResult.Success;

        if (string.IsNullOrEmpty(options.TenantId))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(DeveloperInteractiveSeedOptions)}.{nameof(DeveloperInteractiveSeedOptions.TenantId)} ('{DeveloperInteractiveSeedOptions.DefaultSectionName}:{nameof(DeveloperInteractiveSeedOptions.TenantId)}') is required when the section configures clients or an administrator: name the one tenant to seed."
            );
        }

        if (!options.SeedAdminUser)
            return ValidateOptionsResult.Success;

        var controlPlaneTenantId = TenantResolver.GetControlPlaneTenantId();
        if (!string.Equals(options.TenantId, controlPlaneTenantId, StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(DeveloperInteractiveSeedOptions)}.{nameof(DeveloperInteractiveSeedOptions.TenantId)} ('{DeveloperInteractiveSeedOptions.DefaultSectionName}:{nameof(DeveloperInteractiveSeedOptions.TenantId)}') must name the control-plane tenant '{controlPlaneTenantId}' when the section configures an administrator, whose platform role is read there; it is '{options.TenantId}'."
            );
        }

        return ValidateOptionsResult.Success;
    }
}
