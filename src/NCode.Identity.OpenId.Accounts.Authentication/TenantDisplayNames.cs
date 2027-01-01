// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Reads the name a tenant shows its end users.
/// </summary>
internal static class TenantDisplayNames
{
    /// <summary>
    /// Gets the display name of a tenant's branding. The setting's default is an empty text, which means that the
    /// tenant has no name of its own, so the caller uses what stands for it, such as the mail transport's sender name.
    /// </summary>
    /// <param name="settings">The effective settings of the tenant.</param>
    /// <returns>The display name, or <see langword="null"/> when the tenant sets none.</returns>
    public static string? GetOrDefault(IReadOnlySettingCollection settings)
    {
        var displayName = settings.GetValue(InteractiveSettingKeys.BrandingDisplayName);
        return string.IsNullOrEmpty(displayName) ? null : displayName;
    }
}
