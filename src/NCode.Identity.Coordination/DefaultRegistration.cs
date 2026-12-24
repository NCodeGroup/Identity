// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;
using NCode.Identity.Registration;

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

    /// <summary>
    /// The name of the connection string the <c>resp</c> and <c>postgresql</c> providers connect with.
    /// </summary>
    public const string ConnectionStringName = "coordination";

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
                var respConfiguration = GetConnectionString(configuration, provider);
                builder.AddRespProvider(options => options.Configuration = respConfiguration);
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
        /// <exception cref="InvalidOperationException">A networked provider is named without its connection
        /// string.</exception>
        [PublicAPI]
        public IServiceCollection AddIdentityCoordination(
            IConfiguration configuration,
            string cluster
        )
        {
            ArgumentNullException.ThrowIfNull(serviceCollection);
            ArgumentNullException.ThrowIfNull(configuration);
            ArgumentException.ThrowIfNullOrWhiteSpace(cluster);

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
                });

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
