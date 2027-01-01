// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Server.DevelopmentEnvironment;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.Server;

/// <summary>
/// Provides an explicit, <strong>development-only</strong> opt-in that seeds the public (PKCE-only)
/// single-page-application clients and the confidential BFF clients its configuration declares and a deterministic
/// administrator user into the one tenant its configuration names, so a local host can exercise the interactive
/// authorization-code flow and its frontend surfaces end to end. It is intentionally NOT part of the default
/// registrations and must not be used in production.
/// </summary>
[PublicAPI]
public static class DeveloperInteractiveSeedRegistration
{
    extension(IServiceBuilder<IdentityServer> builder)
    {
        /// <summary>
        /// Registers the development-only seeder for public single-page-application clients, confidential BFF clients
        /// and an administrator user that holds the <c>GlobalAdmin</c> role at the platform. Its inputs are read from
        /// the <c>DeveloperInteractiveSeed</c> configuration section, bound strictly; each part is inert unless its
        /// inputs are configured (there are no built-in clients, and the administrator user requires an explicitly
        /// configured password). The host stops as it starts when the section contains a key that maps to no option,
        /// configures something to seed without naming the tenant, or configures the administrator for a tenant other
        /// than the control-plane tenant. Must not be used in production.
        /// </summary>
        /// <param name="configuration">The <see cref="IConfiguration"/> read for the seeder's settings.</param>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<IdentityServer> AddDeveloperInteractiveSeed(
            IConfiguration configuration
        )
        {
            var serviceCollection = builder.ServiceCollection;

            var section = configuration.GetSection(
                DeveloperInteractiveSeedOptions.DefaultSectionName
            );
            serviceCollection.AddStrictOptions<DeveloperInteractiveSeedOptions>(section);
            serviceCollection.AddOptionsValidator<
                DeveloperInteractiveSeedOptions,
                DeveloperInteractiveSeedOptionsValidator
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<SeedTenantCommand>,
                DeveloperInteractiveSeedHandler
            >();

            return builder;
        }
    }
}
