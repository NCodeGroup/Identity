// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;
using NCode.Identity.Registration;
using NCode.Registration;

namespace NCode.Identity.Coordination;

/// <summary>
/// Registers the NCode.Coordination composition of an NCode.Identity host.
/// </summary>
[PublicAPI]
public static class DefaultRegistration
{
    /// <summary>
    /// The configuration key that names the provider every primitive is bound to.
    /// </summary>
    public const string ProviderKey = "Coordination:Provider";

    private const string SectionName = "Coordination";

    /// <summary>
    /// The name of the connection string the <c>resp</c> and <c>postgresql</c> providers connect with.
    /// </summary>
    public const string ConnectionStringName = "coordination";

    /// <summary>
    /// Gets the connection string a networked provider connects with.
    /// </summary>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="provider">The provider name, which the failure message names.</param>
    /// <returns>The connection string named <see cref="ConnectionStringName"/>.</returns>
    /// <exception cref="InvalidOperationException">The connection string is missing or blank.</exception>
    private static string GetConnectionString(IConfiguration configuration, string provider)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"The coordination provider '{provider}' needs the connection string 'ConnectionStrings:{ConnectionStringName}'."
            );
        }

        return connectionString;
    }

    /// <summary>
    /// Registers the built-in provider that <paramref name="provider"/> names. A name that no built-in provider
    /// takes registers nothing, so it binds to a provider the host registers itself through
    /// <c>AddCoordination</c>.
    /// </summary>
    /// <param name="builder">The coordination builder.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="provider">The provider name.</param>
    /// <exception cref="InvalidOperationException">A networked provider is named without its connection
    /// string.</exception>
    private static void AddProvider(
        ICoordinationBuilder builder,
        IConfiguration configuration,
        string provider
    )
    {
        switch (provider)
        {
            case InProcessCoordinationBuilderExtensions.ProviderName:
                // The in-process provider keeps its promises only while one node runs.
                builder.AddInProcessProvider().UseSingleNode();
                break;

            case RespCoordinationBuilderExtensions.ProviderName:
                var respConnectionString = GetConnectionString(configuration, provider);
                builder.AddRespProvider(options => options.Configuration = respConnectionString);
                break;

            case PostgreSqlCoordinationBuilderExtensions.ProviderName:
                var postgreSqlConnectionString = GetConnectionString(configuration, provider);
                builder.AddPostgreSqlProvider(options =>
                    options.ConnectionString = postgreSqlConnectionString
                );
                break;

            // Any other name binds to a provider the host registers itself through AddCoordination.
        }
    }

    /// <summary>
    /// Composes the host's coordination: the provider, the binding of every primitive to it, the host session and
    /// each need's requirement.
    /// </summary>
    /// <param name="builder">The coordination builder.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="provider">The provider name every primitive is bound to.</param>
    /// <exception cref="InvalidOperationException">A networked provider is named without its connection
    /// string.</exception>
    private static void Compose(
        ICoordinationBuilder builder,
        IConfiguration configuration,
        string provider
    )
    {
        AddProvider(builder, configuration, provider);

        var binding = new ProviderBinding(provider);
        builder.Bind(binding).RequireHostSession();

        foreach (var need in IdentityCoordinationNeeds.All)
        {
            builder.Require(need);
        }
    }

    extension(IServiceCollection serviceCollection)
    {
        /// <summary>
        /// Binds every primitive to the provider <see cref="ProviderKey"/> names, requires each need's guarantees, and
        /// holds one coordination session for the host's lifetime, which the readiness health check reports.
        /// </summary>
        /// <param name="configuration">The host's configuration.</param>
        /// <param name="cluster">The cluster the host's nodes join unless <c>Coordination:Host:Cluster</c> names
        /// one.</param>
        /// <returns>The service collection, for chaining.</returns>
        /// <exception cref="ArgumentNullException">The service collection or the configuration is null.</exception>
        /// <exception cref="ArgumentException">The cluster is null, empty or white space.</exception>
        /// <exception cref="InvalidOperationException">A networked provider is named without its connection
        /// string, or the <c>Coordination</c> section holds a key other than <c>Provider</c> and
        /// <c>Host</c>.</exception>
        [PublicAPI]
        public IServiceCollection AddIdentityCoordination(
            IConfiguration configuration,
            string cluster
        )
        {
            ArgumentNullException.ThrowIfNull(serviceCollection);
            ArgumentNullException.ThrowIfNull(configuration);
            ArgumentException.ThrowIfNullOrWhiteSpace(cluster);

            // A misspelled key must not fall back silently to the single-node provider.
            configuration
                .GetSection(SectionName)
                .ThrowOnUnknownChildren(["Provider", "Host"]);

            var provider =
                configuration[ProviderKey] ?? InProcessCoordinationBuilderExtensions.ProviderName;

            serviceCollection.AddCoordination(builder => Compose(builder, configuration, provider));

            // The defaults come first, so the 'Coordination:Host' section overrides each of them.
            serviceCollection
                .AddOptions<CoordinationHostOptions>()
                .Configure(options =>
                {
                    options.Cluster = cluster;
                    options.NodeId = Environment.MachineName;
                    options.Address = Environment.MachineName;
                })
                // The host section binds strictly, which only fails once the options materialize.
                .ValidateOnStart();

            var hostSection = configuration.GetSection(CoordinationHostOptions.SectionName);
            serviceCollection.AddCoordinationHosting(hostSection);

            serviceCollection
                .AddHealthChecks()
                .AddCoordinationCheck(
                    CoordinationHealthChecksBuilderExtensions.DefaultName,
                    HealthCheckTags.Readiness
                );

            return serviceCollection;
        }
    }
}
