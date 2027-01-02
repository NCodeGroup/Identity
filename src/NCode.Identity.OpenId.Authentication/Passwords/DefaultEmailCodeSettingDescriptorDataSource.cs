// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Microsoft.Extensions.Primitives;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Authentication.Passwords;

/// <summary>
/// Provides an additive <see cref="SettingDescriptor"/> data source for the email-code settings, composed with the base
/// descriptor catalog from the core slice: how long a mailed one-time code is accepted, how many may be mailed per
/// hour, whether a tenant's accounts reset a password, verify an address or complete a sign-in with one, whether every
/// sign-in completes a second factor, and whether an authenticator app is one. The code lifetime and the sends per hour
/// apply to tenants; the other settings apply to tenants and to their connections. No setting is advertised.
/// </summary>
// See ADR-1533 and ADR-1566.
internal class DefaultEmailCodeSettingDescriptorDataSource
    : ICollectionDataSource<SettingDescriptor>
{
    private static ImmutableArray<string> Tenants { get; } = [OpenIdSettingScopes.Tenant];

    private static ImmutableArray<string> TenantsAndConnections { get; } =
    [OpenIdSettingScopes.Tenant, OpenIdSettingScopes.Connection];

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<SettingDescriptor> Collection
    {
        get
        {
            // email_code_lifetime: how long a one-time code mailed to an email address is accepted. Between one minute
            // and one hour; default 10 minutes. Ceiling (Min): a narrower scope may only shorten it.
            var lifetimeMinimum = TimeSpan.FromMinutes(1);
            var lifetimeMaximum = TimeSpan.FromHours(1);
            yield return new SettingDescriptor<TimeSpan>
            {
                Name = OpenIdSettingNames.EmailCodeLifetime,
                AppliesTo = Tenants,
                Rule = SettingRules.Between(lifetimeMinimum, lifetimeMaximum),
                Default = TimeSpan.FromMinutes(10),
                IsDiscoverable = false,
                OnMerge = SettingMerge.Min,
            };

            // email_code_sends_per_hour: the most one-time codes that may be mailed in one hour for one account and
            // purpose. Between 1 and 20; default 5. Ceiling (Min): a narrower scope may only lower it.
            yield return new SettingDescriptor<int>
            {
                Name = OpenIdSettingNames.EmailCodeSendsPerHour,
                AppliesTo = Tenants,
                Rule = SettingRules.Between(1, 20),
                Default = 5,
                IsDiscoverable = false,
                OnMerge = SettingMerge.Min,
            };

            // password_reset_enabled: whether a local account's password may be reset with a mailed one-time code.
            // Default false. Override (Replace): a narrower scope fully replaces the value.
            yield return new SettingDescriptor<bool>
            {
                Name = OpenIdSettingNames.PasswordResetEnabled,
                AppliesTo = TenantsAndConnections,
                Default = false,
                IsDiscoverable = false,
                OnMerge = SettingMerge.Replace,
            };

            // email_verification_enabled: whether a local account may verify its email address with a mailed one-time
            // code. Default false. Override (Replace): a narrower scope fully replaces the value.
            yield return new SettingDescriptor<bool>
            {
                Name = OpenIdSettingNames.EmailVerificationEnabled,
                AppliesTo = TenantsAndConnections,
                Default = false,
                IsDiscoverable = false,
                OnMerge = SettingMerge.Replace,
            };

            // email_mfa_required: whether a local account's sign-in must be completed with a mailed one-time code.
            // Default false. Or: a narrower scope may require it, never lift it.
            yield return new SettingDescriptor<bool>
            {
                Name = OpenIdSettingNames.EmailMfaRequired,
                IsSignInCritical = true,
                AppliesTo = TenantsAndConnections,
                Default = false,
                IsDiscoverable = false,
                OnMerge = SettingMerge.Or,
            };

            // mfa_required: whether every sign-in must complete a second factor of a kind that raises the
            // authentication context. Default false. Or: a narrower scope may require it, never lift it.
            // See ADR-1566 decision 6.
            yield return new SettingDescriptor<bool>
            {
                Name = OpenIdSettingNames.MfaRequired,
                IsSignInCritical = true,
                AppliesTo = TenantsAndConnections,
                Default = false,
                IsDiscoverable = false,
                OnMerge = SettingMerge.Or,
            };

            // totp_enabled: whether an end user can enroll an authenticator app and sign in with its codes. Default
            // true. And: a narrower scope may turn it off, never back on.
            // See ADR-1566 decision 6.
            yield return new SettingDescriptor<bool>
            {
                Name = OpenIdSettingNames.TotpEnabled,
                AppliesTo = TenantsAndConnections,
                Default = true,
                IsDiscoverable = false,
                OnMerge = SettingMerge.And,
            };

            // passkey_enabled: whether an end user can register a passkey and sign in with it. Default true. And: a
            // narrower scope may turn it off, never back on.
            // See ADR-1566 decision 6 and ADR-1568.
            yield return new SettingDescriptor<bool>
            {
                Name = OpenIdSettingNames.PasskeyEnabled,
                AppliesTo = TenantsAndConnections,
                Default = true,
                IsDiscoverable = false,
                OnMerge = SettingMerge.And,
            };

            // recovery_codes_enabled: whether an end user can generate recovery codes and sign in with one. Default
            // true. And: a narrower scope may turn it off, never back on.
            // See ADR-1566 decision 6 and ADR-1567.
            yield return new SettingDescriptor<bool>
            {
                Name = OpenIdSettingNames.RecoveryCodesEnabled,
                AppliesTo = TenantsAndConnections,
                Default = true,
                IsDiscoverable = false,
                OnMerge = SettingMerge.And,
            };
        }
    }
}
