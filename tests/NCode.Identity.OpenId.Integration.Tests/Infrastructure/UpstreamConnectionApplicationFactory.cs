// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NCode.Identity.Events;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Connections;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A <see cref="BootstrapAdminApplicationFactory"/> whose host has the <see cref="UpstreamConnectionStrategy"/>, so its
/// tenants can hold connections that present a credential, and that records every log record and audit event, so a test
/// can assert that no credential reaches them. It resolves tenants by host name beneath the root issuer
/// <c>http://localhost</c>, so a test can create tenants.
/// </summary>
public sealed class UpstreamConnectionApplicationFactory()
    : BootstrapAdminApplicationFactory(
        new Dictionary<string, string?>
        {
            ["OpenId:TenantResolution:StrategyCode"] = OpenIdConstants
                .TenantStrategyCodes
                .DynamicByHost,
            ["OpenId:TenantResolution:Root:Issuer"] = "http://localhost",
            ["OpenId:TenantResolution:DynamicByHost:IssuerTemplate"] =
                CellApplicationFactory.IssuerTemplate,
        },
        CellApplicationFactory.RootTenantId
    )
{
    /// <summary>
    /// Gets the audit events the host published.
    /// </summary>
    public RecordingAuditEventHandler AuditEvents { get; } = new();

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
            serviceCollection.AddSingleton<IConnectionStrategy, UpstreamConnectionStrategy>();
            serviceCollection.AddSingleton<IEventHandler<IAuditEvent>>(AuditEvents);
            serviceCollection.AddSingleton<ILoggerProvider>(new FakeLoggerProvider(Logs));
            serviceCollection.AddLogging(logging =>
                logging.AddFilter<FakeLoggerProvider>(level => level >= LogLevel.Trace)
            );
        });
    }
}
