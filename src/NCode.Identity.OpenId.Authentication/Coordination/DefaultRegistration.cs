// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.Coordination;

/// <summary>
/// Provides extension methods to configure the services that key the library's coordination state.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">
    /// The <see cref="IServiceBuilder"/> to configure services for <see cref="OpenIdAuthenticationLibrary"/>.
    /// </param>
    extension(IServiceBuilder<OpenIdAuthenticationLibrary> builder)
    {
        /// <summary>
        /// Configures the tenant keyspaces. The composition root registers the coordination primitives themselves, and
        /// the host options that name the cluster the keyspaces belong to, by <c>AddIdentityCoordination</c>.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddCoordinationServices()
        {
            builder.ServiceCollection.TryAddSingleton<TenantKeyspaces>();

            return builder;
        }
    }
}
