// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Provides the extension methods that register a claim shaper.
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
        /// Registers a claim shaper that runs at each of the stages, with no relation to another shaper.
        /// </summary>
        /// <typeparam name="TShaper">The type that implements <see cref="IClaimShaper"/>.</typeparam>
        /// <param name="name">The name that identifies the shaper.</param>
        /// <param name="stages">The names of the stages the shaper runs at, from
        /// <see cref="ClaimShapingStages"/>.</param>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        /// <exception cref="ArgumentException">The name is empty or there is no stage.</exception>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddClaimShaper<TShaper>(
            string name,
            params string[] stages
        )
            where TShaper : class, IClaimShaper
        {
            ArgumentNullException.ThrowIfNull(stages);

            return builder.AddClaimShaper<TShaper>(
                name,
                options =>
                {
                    foreach (var stage in stages)
                        options.Stages.Add(stage);
                }
            );
        }

        /// <summary>
        /// Registers a claim shaper with the stages it runs at and the shapers it runs before and after, as the
        /// callback states them.
        /// </summary>
        /// <typeparam name="TShaper">The type that implements <see cref="IClaimShaper"/>.</typeparam>
        /// <param name="name">The name that identifies the shaper.</param>
        /// <param name="configure">The callback that states the shaper's stages and relations.</param>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        /// <exception cref="ArgumentException">The name is empty or white space, or the callback states no
        /// stage.</exception>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddClaimShaper<TShaper>(
            string name,
            Action<ClaimShaperOptions> configure
        )
            where TShaper : class, IClaimShaper
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);

            var options = new ClaimShaperOptions();
            configure(options);
            if (options.Stages.Count == 0)
                throw new ArgumentException(
                    "A claim shaper runs at one stage at least.",
                    nameof(configure)
                );

            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<TShaper>();
            var registration = new ClaimShaperRegistration
            {
                Name = name,
                Stages = options.Stages.ToArray(),
                Before = options.Before.ToArray(),
                After = options.After.ToArray(),
                IsRequired = options.IsRequired,
                ShaperType = typeof(TShaper),
            };
            serviceCollection.AddSingleton(registration);

            return builder;
        }
    }
}
