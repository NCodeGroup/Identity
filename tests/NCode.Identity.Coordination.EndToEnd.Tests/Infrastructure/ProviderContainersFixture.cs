// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Testcontainers.PostgreSql;
using Xunit;

namespace NCode.Identity.Coordination.EndToEnd.Tests.Infrastructure;

/// <summary>
/// The Valkey and PostgreSQL containers the <c>resp</c> and <c>postgresql</c> providers connect to.
/// </summary>
public sealed class ProviderContainersFixture : IAsyncLifetime
{
    internal const string ValkeyImage =
        "valkey/valkey:9.2.0@sha256:1c2b25b09f354c66fe994733acdf12fcfd4bdf6f3bd92b88a93a70378d884056";

    private const string PostgreSqlImage =
        "postgres:18@sha256:5bf055c7e002b432aea71501b03b09c53097f68e4456a87529efb48637fae579";

    private const ushort ValkeyPort = 6379;

    // Testcontainers turns fsync off, which the postgresql provider refuses, so the server runs durable.
    private static string[] DurableCommand { get; } =
    ["-c", "fsync=on", "-c", "full_page_writes=on", "-c", "synchronous_commit=on"];

    private IContainer? ValkeyOrNull { get; set; }
    private PostgreSqlContainer? PostgreSqlOrNull { get; set; }

    /// <summary>
    /// Gets the Valkey server's connection string.
    /// </summary>
    public string RespConnectionString
    {
        get
        {
            var valkey = ValkeyOrNull ?? throw NotInitialized();
            var port = valkey.GetMappedPublicPort(ValkeyPort);
            return $"{valkey.Hostname}:{port}";
        }
    }

    /// <summary>
    /// Gets the PostgreSQL server's connection string.
    /// </summary>
    public string PostgreSqlConnectionString =>
        PostgreSqlOrNull?.GetConnectionString() ?? throw NotInitialized();

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        var waitStrategy = Wait.ForUnixContainer()
            .UntilMessageIsLogged("Ready to accept connections");
        var valkey = new ContainerBuilder(ValkeyImage)
            .WithPortBinding(ValkeyPort, true)
            .WithWaitStrategy(waitStrategy)
            .Build();
        ValkeyOrNull = valkey;

        var postgreSql = new PostgreSqlBuilder(PostgreSqlImage).WithCommand(DurableCommand).Build();
        PostgreSqlOrNull = postgreSql;

        var valkeyStart = valkey.StartAsync();
        var postgreSqlStart = postgreSql.StartAsync();
        await Task.WhenAll(valkeyStart, postgreSqlStart);
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (ValkeyOrNull is not null)
        {
            await ValkeyOrNull.DisposeAsync();
        }

        if (PostgreSqlOrNull is not null)
        {
            await PostgreSqlOrNull.DisposeAsync();
        }
    }

    private static InvalidOperationException NotInitialized() =>
        new("The coordination containers are not started.");
}
