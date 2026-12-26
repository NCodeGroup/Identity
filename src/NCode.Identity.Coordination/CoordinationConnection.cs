// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Data.Common;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;
using NCode.Registration;
using StackExchange.Redis;

namespace NCode.Identity.Coordination;

/// <summary>
/// The connection of a networked coordination provider, resolved from configuration in one of two forms: a finished
/// connection string under <c>ConnectionStrings:coordination</c>, or its parts under the <c>CoordinationConnection</c>
/// section (<c>Host</c>, <c>Port</c>, <c>Name</c>, <c>Username</c> and <c>Password</c>, the values an operator writes
/// to its Secret). The parts are assembled as values, never spliced into a string, so a password that holds <c>,</c>,
/// <c>;</c>, <c>'</c> or <c>"</c> stays a password, and the assembled connection always uses TLS and verifies the
/// server's certificate. A message names configuration paths and never holds a configured value.
/// </summary>
// See ADR-1510.
internal sealed class CoordinationConnection
{
    private const int DefaultRespPort = 6379;

    private CoordinationConnection(string? connectionString, ConfigurationOptions? respOptions)
    {
        ConnectionString = connectionString;
        RespOptions = respOptions;
    }

    /// <summary>
    /// Gets the connection string the provider connects with: the finished one, or the one the <c>postgresql</c>
    /// provider's parts assemble. It is <see langword="null"/> for the <c>resp</c> provider's parts.
    /// </summary>
    public string? ConnectionString { get; }

    /// <summary>
    /// Gets the StackExchange.Redis options the <c>resp</c> provider's parts assemble, or <see langword="null"/> for
    /// every other connection.
    /// </summary>
    public ConfigurationOptions? RespOptions { get; }

    /// <summary>
    /// Resolves the connection of <paramref name="provider"/> from <paramref name="configuration"/>. The parts section
    /// binds strictly for every provider; only the <c>resp</c> and <c>postgresql</c> providers connect with it.
    /// </summary>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="provider">The provider name, which the failure messages name.</param>
    /// <returns>The connection, which holds nothing for a provider that is not networked.</returns>
    /// <exception cref="InvalidOperationException">The section holds a key that is not one of the parts, or a networked
    /// provider has both forms, neither form, an incomplete set of parts, a part it does not take, or a port that is
    /// not a number from 1 to 65535.</exception>
    public static CoordinationConnection Resolve(IConfiguration configuration, string provider)
    {
        var parts = new CoordinationConnectionParts();
        configuration.GetSection(DefaultRegistration.ConnectionSectionName).BindStrictly(parts);

        var isResp = provider == RespCoordinationBuilderExtensions.ProviderName;
        var isPostgreSql = provider == PostgreSqlCoordinationBuilderExtensions.ProviderName;
        if (!isResp && !isPostgreSql)
            return new CoordinationConnection(null, null);

        var connectionString = configuration.GetConnectionString(
            DefaultRegistration.ConnectionStringName
        );

        string?[] partValues = [parts.Host, parts.Port, parts.Name, parts.Username, parts.Password];

        var hasConnectionString = !string.IsNullOrWhiteSpace(connectionString);
        var hasParts = partValues.Any(part => !string.IsNullOrEmpty(part));

        if (hasConnectionString && hasParts)
        {
            throw new InvalidOperationException(
                $"The connection string 'ConnectionStrings:{DefaultRegistration.ConnectionStringName}' and the "
                    + $"'{DefaultRegistration.ConnectionSectionName}' parts are both configured; configure exactly "
                    + "one of them."
            );
        }

        if (hasConnectionString)
            return new CoordinationConnection(connectionString, null);

        if (!hasParts)
        {
            throw new InvalidOperationException(
                $"The coordination provider '{provider}' needs the connection string "
                    + $"'ConnectionStrings:{DefaultRegistration.ConnectionStringName}' or the "
                    + $"'{DefaultRegistration.ConnectionSectionName}' parts."
            );
        }

        if (isResp)
        {
            var respOptions = CreateRespOptions(parts);
            return new CoordinationConnection(null, respOptions);
        }

        var postgreSqlConnectionString = CreatePostgreSqlConnectionString(parts);
        return new CoordinationConnection(postgreSqlConnectionString, null);
    }

    /// <summary>
    /// Assembles the <c>resp</c> provider's options from the parts: the host and port, the optional user name and
    /// password, and TLS.
    /// </summary>
    /// <param name="parts">The parts.</param>
    /// <returns>The options.</returns>
    /// <exception cref="InvalidOperationException">The host is missing, the database is set, or the port is not a
    /// number from 1 to 65535.</exception>
    private static ConfigurationOptions CreateRespOptions(CoordinationConnectionParts parts)
    {
        if (string.IsNullOrEmpty(parts.Host))
        {
            throw new InvalidOperationException(
                $"The '{DefaultRegistration.ConnectionSectionName}' parts are incomplete; set "
                    + $"{DefaultRegistration.ConnectionSectionName}:{nameof(CoordinationConnectionParts.Host)}."
            );
        }

        if (!string.IsNullOrEmpty(parts.Name))
        {
            throw new InvalidOperationException(
                $"The '{DefaultRegistration.ConnectionSectionName}:{nameof(CoordinationConnectionParts.Name)}' "
                    + $"value is set, but the coordination provider '{RespCoordinationBuilderExtensions.ProviderName}' "
                    + "takes no database."
            );
        }

        var port = ParsePort(parts.Port) ?? DefaultRespPort;

        // The connection retries in the background, so a server that is not reachable yet holds the host not ready
        // instead of failing its start.
        var options = new ConfigurationOptions
        {
            AbortOnConnectFail = false,
            Ssl = true,
            User = string.IsNullOrEmpty(parts.Username) ? null : parts.Username,
            Password = string.IsNullOrEmpty(parts.Password) ? null : parts.Password,
        };
        options.EndPoints.Add(parts.Host, port);

        return options;
    }

    /// <summary>
    /// Assembles the <c>postgresql</c> provider's Npgsql connection string from the parts, with
    /// <c>SSL Mode=VerifyFull</c>.
    /// </summary>
    /// <param name="parts">The parts.</param>
    /// <returns>The connection string.</returns>
    /// <exception cref="InvalidOperationException">The host, database, user name or password is missing, or the port is
    /// not a number from 1 to 65535.</exception>
    private static string CreatePostgreSqlConnectionString(CoordinationConnectionParts parts)
    {
        List<string> missing = [];
        if (string.IsNullOrEmpty(parts.Host))
            missing.Add(nameof(CoordinationConnectionParts.Host));
        if (string.IsNullOrEmpty(parts.Name))
            missing.Add(nameof(CoordinationConnectionParts.Name));
        if (string.IsNullOrEmpty(parts.Username))
            missing.Add(nameof(CoordinationConnectionParts.Username));
        if (string.IsNullOrEmpty(parts.Password))
            missing.Add(nameof(CoordinationConnectionParts.Password));
        if (missing.Count > 0)
        {
            var missingPaths = missing.Select(part =>
                $"{DefaultRegistration.ConnectionSectionName}:{part}"
            );
            var missingParts = string.Join(", ", missingPaths);
            throw new InvalidOperationException(
                $"The '{DefaultRegistration.ConnectionSectionName}' parts are incomplete; set {missingParts}."
            );
        }

        var builder = new DbConnectionStringBuilder
        {
            ["Host"] = parts.Host,
            ["Database"] = parts.Name,
            ["Username"] = parts.Username,
            ["Password"] = parts.Password,
            ["SSL Mode"] = "VerifyFull",
        };

        var port = ParsePort(parts.Port);
        if (port is not null)
            builder["Port"] = port.Value.ToString(CultureInfo.InvariantCulture);

        return builder.ConnectionString;
    }

    /// <summary>
    /// Parses the port part.
    /// </summary>
    /// <param name="port">The port part.</param>
    /// <returns>The port, or <see langword="null"/> when the part is not set.</returns>
    /// <exception cref="InvalidOperationException">The port is not a number from 1 to 65535.</exception>
    private static int? ParsePort(string? port)
    {
        if (string.IsNullOrEmpty(port))
            return null;

        if (
            !int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var portNumber)
            || portNumber is < 1 or > 65535
        )
        {
            throw new InvalidOperationException(
                $"The '{DefaultRegistration.ConnectionSectionName}:{nameof(CoordinationConnectionParts.Port)}' "
                    + "value is not a port number from 1 to 65535."
            );
        }

        return portNumber;
    }

    /// <summary>
    /// Registers the connection the <c>resp</c> provider's parts assemble, which the service provider owns and
    /// disposes. A connection string registers nothing, since the provider opens and owns its own connection.
    /// </summary>
    /// <param name="serviceCollection">The service collection.</param>
    public void Register(IServiceCollection serviceCollection)
    {
        if (RespOptions is not { } respOptions)
            return;

        serviceCollection.AddKeyedSingleton<IConnectionMultiplexer>(
            DefaultRegistration.ConnectionStringName,
            (_, _) => ConnectionMultiplexer.Connect(respOptions)
        );
    }

    /// <summary>
    /// Sets the <c>resp</c> provider's connection: the finished configuration string, or the connection that
    /// <see cref="Register"/> adds.
    /// </summary>
    /// <param name="options">The provider's options.</param>
    public void ConfigureResp(RespProviderOptions options)
    {
        if (RespOptions is null)
        {
            options.Configuration = ConnectionString;
            return;
        }

        options.Connection = serviceProvider =>
            serviceProvider.GetRequiredKeyedService<IConnectionMultiplexer>(
                DefaultRegistration.ConnectionStringName
            );
    }

    /// <summary>
    /// Sets the <c>postgresql</c> provider's connection string.
    /// </summary>
    /// <param name="options">The provider's options.</param>
    public void ConfigurePostgreSql(PostgreSqlProviderOptions options) =>
        options.ConnectionString = ConnectionString;
}
