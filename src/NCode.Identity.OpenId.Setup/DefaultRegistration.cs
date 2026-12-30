// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Management;
using NCode.Identity.OpenId.Setup.RateLimiting;
using NCode.Identity.RateLimiting;
using NCode.Identity.Registration.AspNetCore;
using NCode.LiveCollections;
using NCode.Registration;

namespace NCode.Identity.OpenId.Setup;

/// <summary>
/// Provides the opt-in registration for the one-time instance setup: the wizard and the headless command that create an
/// instance's root administrator, guarded by a one-time setup token.
/// </summary>
[PublicAPI]
public static class DefaultRegistration
{
    private static string? ResolveBundleRootPath(string? bundleRootPath, string contentRootPath) =>
        string.IsNullOrWhiteSpace(bundleRootPath)
            ? bundleRootPath
            : Path.GetFullPath(bundleRootPath, contentRootPath);

    /// <param name="builder">The <see cref="OpenIdManagementLibrary"/> builder this capability extends.</param>
    extension(IServiceBuilder<OpenIdManagementLibrary> builder)
    {
        /// <summary>
        /// Registers the one-time instance setup and maps its <c>/setup</c> routes. <see cref="SetupOptions"/> is bound
        /// from the <c>Setup</c> configuration section, and a relative bundle path is resolved against the content
        /// root.
        /// </summary>
        /// <remarks>
        /// The section is bound strictly and checked when the host starts: a key that maps to no option, a configured
        /// token shorter than <see cref="SetupDefaults.MinimumTokenLength"/>, a generated-token lifetime outside one
        /// minute to twenty-four hours, and a root administrator with a username or a password alone stop the host with
        /// an error naming the key. The setup surface is served over HTTPS only, or also over plain HTTP from a
        /// loopback remote address when the <c>LocalDevelopment:Enabled</c> switch is on. Its token checks and root
        /// creations are limited by the <c>setup_attempts</c> limit of its <c>setup</c> rate-limit surface, counted in
        /// the host scope that the <see cref="OpenIdManagementLibrary"/> builder proves is registered, since
        /// <c>AddOpenIdManagementLibrary(rateLimitingBuilder)</c> takes the rate-limiting builder.
        /// </remarks>
        /// <param name="configuration">The <see cref="IConfiguration"/> read for the setup settings and the
        /// <c>LocalDevelopment</c> switch.</param>
        /// <param name="hostEnvironment">The <see cref="IHostEnvironment"/> whose content root anchors a relative
        /// bundle path.</param>
        /// <returns>The same <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdManagementLibrary> AddInstanceSetup(
            IConfiguration configuration,
            IHostEnvironment hostEnvironment
        )
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(configuration);
            ArgumentNullException.ThrowIfNull(hostEnvironment);

            var serviceCollection = builder.ServiceCollection;

            var section = configuration.GetSection(SetupOptions.SectionName);

            // ValidateOnStart materializes the options as the host starts, so a strict-binding failure stops the host
            // before it accepts traffic (ADR-1137).
            serviceCollection
                .AddStrictOptions<SetupOptions>(section)
                .PostConfigure(options =>
                    options.BundleRootPath = ResolveBundleRootPath(
                        options.BundleRootPath,
                        hostEnvironment.ContentRootPath
                    )
                );

            serviceCollection.AddLocalDevelopmentOptions(configuration);

            serviceCollection.TryAddSingleton(TimeProvider.System);

            serviceCollection.AddOptionsValidator<SetupOptions, SetupOptionsValidator>();

            serviceCollection.TryAddSingleton<SetupProcessClock>();
            serviceCollection.TryAddSingleton<ISetupTokenService, DefaultSetupTokenService>();
            serviceCollection.TryAddSingleton<IInstanceSetupService, DefaultInstanceSetupService>();

            // The 'recover-admin' command reads the administrator it restores from the 'Recovery' section, bound
            // strictly and checked as the host starts like the setup options.
            var recoverySection = configuration.GetSection(RecoveryOptions.SectionName);
            serviceCollection.AddStrictOptions<RecoveryOptions>(recoverySection);
            serviceCollection.TryAddSingleton<
                IAdministratorRecoveryService,
                DefaultAdministratorRecoveryService
            >();
            serviceCollection.TryAddSingleton<
                ISignInRecoveryService,
                DefaultSignInRecoveryService
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IHostedService,
                InstanceSetupHostedService
            >();

            serviceCollection.TryAddSingleton<ISetupSurfaceGate, DefaultSetupSurfaceGate>();

            // The setup surface's rate limit, judged by the rate-limit gate that limits the setup group (ADR-1246).
            serviceCollection.TryAddEnumerableSingleton<IRateLimitSurface, SetupRateLimitSurface>();
            var hostSurface = new HostRateLimitSurface { Name = SetupRateLimits.Surface };
            serviceCollection.AddSingleton(hostSurface);
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<RateLimitDescriptor>,
                SetupRateLimitDescriptorDataSource
            >();
            serviceCollection.TryAddSingleton<SetupPageHandler>();
            serviceCollection.TryAddSingleton<SetupApiHandler>();

            builder.AddEndpointGroup<SetupEndpointGroup>();

            return builder;
        }
    }
}
