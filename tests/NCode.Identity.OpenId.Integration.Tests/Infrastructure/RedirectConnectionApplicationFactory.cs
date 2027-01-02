// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NCode.Identity.OpenId.Connections;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A <see cref="HostApplicationFactory"/> whose host has the <see cref="TestRedirectConnectionStrategy"/>, so its
/// tenant can hold a connection that signs users in by redirect, and whose clock is <see cref="Clock"/>, so a test can
/// move past a redirect sign-in's lifetime.
/// </summary>
public sealed class RedirectConnectionApplicationFactory : HostApplicationFactory
{
    /// <summary>
    /// Gets the clock of the host, which every host this factory derives shares.
    /// </summary>
    public OffsetTimeProvider Clock { get; } = new();

    /// <summary>
    /// Gets the log records the host wrote, at every level.
    /// </summary>
    public FakeLogCollector Logs { get; } = new();

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(serviceCollection =>
        {
            var formPostStrategy = new TestRedirectConnectionStrategy(
                TestRedirectConnectionStrategy.StrategyName,
                acceptsFormPost: true
            );
            var getOnlyStrategy = new TestRedirectConnectionStrategy(
                TestRedirectConnectionStrategy.GetOnlyStrategyName,
                acceptsFormPost: false
            );
            serviceCollection.AddSingleton<IConnectionStrategy>(formPostStrategy);
            serviceCollection.AddSingleton<IConnectionStrategy>(getOnlyStrategy);
            serviceCollection.AddSingleton<TimeProvider>(Clock);
            serviceCollection.AddSingleton<ILoggerProvider>(new FakeLoggerProvider(Logs));
            serviceCollection.AddLogging(logging =>
                logging.AddFilter<FakeLoggerProvider>(level => level >= LogLevel.Trace)
            );
        });
    }
}
