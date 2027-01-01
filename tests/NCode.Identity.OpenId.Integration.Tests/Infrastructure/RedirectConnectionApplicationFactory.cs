// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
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

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(serviceCollection =>
        {
            serviceCollection.AddSingleton<IConnectionStrategy, TestRedirectConnectionStrategy>();
            serviceCollection.AddSingleton<TimeProvider>(Clock);
        });
    }
}
