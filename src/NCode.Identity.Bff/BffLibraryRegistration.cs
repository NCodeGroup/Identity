// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using NCode.Identity.AspNetCore;
using NCode.Identity.Bff.Options;
using NCode.Registration;

namespace NCode.Identity.Bff;

/// <summary>
/// Provides extension methods for <see cref="IServiceBuilder{T}"/> to configure the backend-for-frontend (BFF) library.
/// </summary>
[PublicAPI]
public static class BffLibraryRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder{T}"/> to configure services for
    /// <see cref="BffLibrary"/>.</param>
    extension(IServiceBuilder<BffLibrary> builder)
    {
        /// <summary>
        /// Binds <see cref="BffOptions"/> strictly from the <c>Bff</c> section of <paramref name="configuration"/> with
        /// <c>AddStrictOptions</c>, so a key that maps to no option stops the host as it starts, and follows the
        /// section's reloads: a reload that binds and passes every options validator reaches the BFF's frontends
        /// without a restart, and any other reload is logged and changes nothing. The key rings that a frontend names
        /// are the protocol client's, loaded by <c>AddOpenIdClientKeyRings</c>. The <c>LocalDevelopment</c> section
        /// turns on the relaxations a local inner-loop host needs; without it the BFF validates its URLs strictly.
        /// </summary>
        /// <param name="configuration">The <see cref="IConfiguration"/> read for the BFF settings.</param>
        /// <returns>The <see cref="IServiceBuilder{T}"/> so that additional calls can be chained.</returns>
        // See ADR-1442.
        // See ADR-1479.
        public IServiceBuilder<BffLibrary> AddBffConfiguration(IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(configuration);

            var section = configuration.GetSection(BffDefaults.ConfigurationSectionName);

            builder.ServiceCollection.AddLocalDevelopmentOptions(configuration);
            builder.ServiceCollection.AddStrictOptions<BffOptions>(section);

            return builder;
        }
    }
}
