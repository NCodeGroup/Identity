// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Management;
using NCode.Identity.Settings;
using NCode.Jose;

namespace NCode.Identity.OpenId.Accounts.Management;

/// <summary>
/// Provides the rules for the claims that the management API stores on a local account.
/// </summary>
internal static class LocalAccountClaimRules
{
    /// <summary>
    /// Gets the error for the first claim type that a local account may not hold, or <c>null</c> when it may hold every
    /// one of the <paramref name="claimTypes"/>. The error for a claim that a field of the account supplies names that
    /// field.
    /// </summary>
    /// <param name="serverOwnedClaimTypeCatalog">The catalog of the claim types the server owns.</param>
    /// <param name="claimTypes">The types of the claims that a request supplies.</param>
    /// <param name="settings">The effective settings of the account's connection.</param>
    /// <returns>A <see cref="ManagementError"/> describing the refusal, or <c>null</c> when valid.</returns>
    public static ManagementError? GetClaimErrorOrDefault(
        IServerOwnedClaimTypeCatalog serverOwnedClaimTypeCatalog,
        IEnumerable<string> claimTypes,
        IReadOnlySettingCollection settings
    )
    {
        foreach (var claimType in claimTypes)
        {
            if (LocalAccountClaimTypes.CanHold(serverOwnedClaimTypeCatalog, claimType, settings))
            {
                continue;
            }

            return new ManagementError
            {
                StatusCode = StatusCodes.Status400BadRequest,
                Detail = GetDetail(claimType),
            };
        }

        return null;
    }

    /// <summary>
    /// Gets the message that refuses a claim type.
    /// </summary>
    /// <param name="claimType">The refused claim type.</param>
    /// <returns>The message, which names the field of the account to set instead when there is one.</returns>
    private static string GetDetail(string claimType)
    {
        if (
            string.Equals(
                claimType,
                JoseClaimNames.Payload.Name,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return "The 'name' claim is the account's display name; set displayName instead.";
        }

        if (
            string.Equals(
                claimType,
                JoseClaimNames.Payload.EmailVerified,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return "The 'email_verified' claim says whether the account's email address is verified; set emailVerified instead.";
        }

        return $"The server states the '{claimType}' claim itself, so a local account can't hold it.";
    }
}
