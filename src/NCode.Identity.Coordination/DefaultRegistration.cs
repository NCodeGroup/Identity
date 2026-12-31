// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Coordination;
using NCode.Identity.Dispatch;
using NCode.Identity.Registration;
using NCode.Jose.DPoP;
using NCode.Jose.Replay;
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
    /// The configuration section that holds the parts the <c>resp</c> and <c>postgresql</c> providers connect with when
    /// no connection string is configured: <c>Host</c>, <c>Port</c>, <c>Name</c>, <c>Username</c> and <c>Password</c>,
    /// <c>CaCertificatesPath</c>, the path of the PEM file of the authorities that sign the server's certificate, and,
    /// for the <c>resp</c> provider alone, <c>Sentinel</c>, the Sentinels that name the server.
    /// </summary>
    internal const string ConnectionSectionName = "CoordinationConnection";

    /// <summary>
    /// Registers the built-in provider that <paramref name="provider"/> names. A name that no built-in provider takes
    /// registers nothing, so it binds to a provider the host registers itself through <c>AddCoordination</c>.
    /// </summary>
    /// <param name="builder">The coordination builder.</param>
    /// <param name="provider">The provider name.</param>
    /// <param name="connection">The connection a networked provider connects with.</param>
    private static void AddProvider(
        ICoordinationBuilder builder,
        string provider,
        CoordinationConnection connection
    )
    {
        switch (provider)
        {
            case InProcessCoordinationBuilderExtensions.ProviderName:
                // The in-process provider keeps its promises only while one node runs.
                builder.AddInProcessProvider().UseSingleNode();
                break;

            case RespCoordinationBuilderExtensions.ProviderName:
                builder.AddRespProvider(connection.ConfigureResp);
                break;

            case PostgreSqlCoordinationBuilderExtensions.ProviderName:
                builder.AddPostgreSqlProvider(connection.ConfigurePostgreSql);
                break;

            // Any other name binds to a provider the host registers itself through AddCoordination.
        }
    }

    /// <summary>
    /// Composes the host's coordination: the provider, the binding of every primitive to it, the host session and each
    /// need's requirement.
    /// </summary>
    /// <param name="builder">The coordination builder.</param>
    /// <param name="provider">The provider name every primitive is bound to.</param>
    /// <param name="connection">The connection a networked provider connects with.</param>
    private static void Compose(
        ICoordinationBuilder builder,
        string provider,
        CoordinationConnection connection
    )
    {
        AddProvider(builder, provider, connection);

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
        /// <exception cref="InvalidOperationException">A networked provider is named without its connection string or
        /// its parts, with both, or with parts that are incomplete or that it does not take; the <c>in-process</c>
        /// provider is named with either; the <c>CoordinationConnection</c> section holds a key that is not one of the
        /// parts; or the <c>Coordination</c> section holds a key other than <c>Provider</c> and
        /// <c>Host</c>.</exception>
        /// <remarks>
        /// NCode.Jose's <see cref="IReplayCache"/> and <see cref="IDPoPNonceService"/> resolve to the
        /// coordination-backed, partitioned implementations: this call replaces any registration of either made before
        /// it, so a host that replaces either registers its own after this call. The same holds for the
        /// <see cref="IDispatchCoordinator"/> of the dispatch drainers.
        /// </remarks>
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
            configuration.GetSection(SectionName).ThrowOnUnknownChildren(["Provider", "Host"]);

            var provider =
                configuration[ProviderKey] ?? InProcessCoordinationBuilderExtensions.ProviderName;

            var connection = CoordinationConnection.Resolve(configuration, provider);
            connection.Register(serviceCollection);

            serviceCollection.AddCoordination(builder => Compose(builder, provider, connection));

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

            // These replace the in-memory defaults of NCode.Jose, whichever registers first.
            var replayCache = ServiceDescriptor.Singleton<IReplayCache, CoordinationReplayCache>();
            serviceCollection.Replace(replayCache);

            var nonceService = ServiceDescriptor.Singleton<
                IDPoPNonceService,
                CoordinationDPoPNonceService
            >();
            serviceCollection.Replace(nonceService);

            // The dispatch drainers wake, release and bound through the host's coordination, whichever registers first.
            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.TryAddSingleton(Random.Shared);
            var dispatchCoordinator = ServiceDescriptor.Singleton<
                IDispatchCoordinator,
                CoordinationDispatchCoordinator
            >();
            serviceCollection.Replace(dispatchCoordinator);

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
