// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using NCode.LiveCollections;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.Settings;

/// <summary>
/// Provides extension methods to contribute the authentication slice's protocol-specific setting descriptors to the
/// shared, composable setting-descriptor catalog.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdAuthenticationLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdAuthenticationLibrary> builder)
    {
        /// <summary>
        /// Contributes the client-authentication-dependent setting descriptors to the catalog.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddClientSettingServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<SettingDescriptor>,
                DefaultClientSettingDescriptorDataSource
            >();

            // The FAPI 2.0 and FAPI 1.0 Advanced security profiles; the catalog (Core) resolves them from this strategy
            // collection.
            serviceCollection.TryAddEnumerableSingleton<ISecurityProfile, Fapi2SecurityProfile>();
            serviceCollection.TryAddEnumerableSingleton<
                ISecurityProfile,
                Fapi1AdvancedSecurityProfile
            >();

            return builder;
        }
    }
}
