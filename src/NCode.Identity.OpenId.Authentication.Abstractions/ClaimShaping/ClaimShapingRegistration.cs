// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Provides the extension method that registers a claim shaper.
/// </summary>
// See ADR-1570.
[PublicAPI]
public static class ClaimShapingRegistration
{
    /// <param name="builder">The <see cref="OpenIdAuthenticationLibrary"/> builder the shaper is registered
    /// with.</param>
    extension(IServiceBuilder<OpenIdAuthenticationLibrary> builder)
    {
        /// <summary>
        /// Registers a claim shaper, which runs at each of the stages in the order the shapers are registered.
        /// </summary>
        /// <typeparam name="TShaper">The type that implements <see cref="IClaimShaper"/>.</typeparam>
        /// <param name="name">The name that identifies the shaper.</param>
        /// <param name="stages">The names of the stages the shaper runs at, from <see cref="ClaimShapingStages"/>.</param>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        /// <exception cref="ArgumentException">The name is empty or there is no stage.</exception>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddClaimShaper<TShaper>(
            string name,
            params string[] stages
        )
            where TShaper : class, IClaimShaper
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentNullException.ThrowIfNull(stages);
            if (stages.Length == 0)
                throw new ArgumentException("A claim shaper runs at one stage at least.", nameof(stages));

            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<TShaper>();
            var registration = new ClaimShaperRegistration
            {
                Name = name,
                Stages = stages.ToArray(),
                ShaperType = typeof(TShaper),
            };
            serviceCollection.AddSingleton(registration);

            return builder;
        }
    }
}
