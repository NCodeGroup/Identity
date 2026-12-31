// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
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
/// to its Secret, <c>CaCertificatesPath</c>, the authorities that sign the server's certificate, and <c>Sentinel</c>,
/// the Sentinels that name the server in place of <c>Host</c> and <c>Port</c>). The parts are assembled as values,
/// never spliced into a string, so a password that holds <c>,</c>, <c>;</c>, <c>'</c> or <c>"</c> stays a password, and
/// the assembled connection always uses TLS and verifies the certificate of the server and of each Sentinel, against
/// the authorities in <c>CaCertificatesPath</c> when it is set. A message names configuration paths and never holds a
/// configured value.
/// </summary>
// See ADR-1510.
internal sealed class CoordinationConnection
{
    /// <summary>
    /// The port the <c>resp</c> provider's parts connect to when they set no <c>Port</c>, the port a Valkey server
    /// listens on by default.
    /// </summary>
    private const int DefaultRespPort = 6379;

    /// <summary>
    /// The port a Sentinel's address connects to when it names none, the port a Valkey Sentinel listens on by default.
    /// </summary>
    private const int DefaultSentinelPort = 26379;

    /// <summary>
    /// The configuration section of the Sentinels, which the messages name.
    /// </summary>
    private const string SentinelSectionName =
        DefaultRegistration.ConnectionSectionName
        + ":"
        + nameof(CoordinationConnectionParts.Sentinel);

    /// <summary>
    /// Initializes the connection that <see cref="Resolve"/> resolves from configuration, the only way to create one.
    /// </summary>
    /// <param name="connectionString">The connection string the provider connects with, or
    /// <see langword="null"/>.</param>
    /// <param name="respOptions">The options the <c>resp</c> provider's parts assemble, or
    /// <see langword="null"/>.</param>
    /// <param name="respCertificateValidation">The check of the <c>resp</c> server's certificate, or
    /// <see langword="null"/>.</param>
    private CoordinationConnection(
        string? connectionString,
        ConfigurationOptions? respOptions,
        RemoteCertificateValidationCallback? respCertificateValidation
    )
    {
        ConnectionString = connectionString;
        RespOptions = respOptions;
        RespCertificateValidation = respCertificateValidation;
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
    /// Gets the check of the server's certificate that <see cref="RespOptions"/> carries when the <c>resp</c>
    /// provider's parts set <c>CaCertificatesPath</c>, or <see langword="null"/> for every other connection.
    /// </summary>
    public RemoteCertificateValidationCallback? RespCertificateValidation { get; }

    /// <summary>
    /// Resolves the connection of <paramref name="provider"/> from <paramref name="configuration"/>. The parts section
    /// binds strictly for every provider; only the <c>resp</c> and <c>postgresql</c> providers connect with it, and the
    /// <c>in-process</c> provider, which connects to nothing, refuses a connection string or parts.
    /// </summary>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="provider">The provider name, which the failure messages name.</param>
    /// <returns>The connection, which holds nothing for a provider that is not networked.</returns>
    /// <exception cref="InvalidOperationException">The section holds a key that is not one of the parts, the
    /// <c>in-process</c> provider has either form, or a networked provider has both forms, neither form, an incomplete
    /// set of parts, a part it does not take, a port that is not a number from 1 to 65535, or a Sentinel's address that
    /// is not valid.</exception>
    public static CoordinationConnection Resolve(IConfiguration configuration, string provider)
    {
        var parts = new CoordinationConnectionParts();
        configuration.GetSection(DefaultRegistration.ConnectionSectionName).BindStrictly(parts);

        var connectionString = configuration.GetConnectionString(
            DefaultRegistration.ConnectionStringName
        );

        string?[] partValues =
        [
            parts.Host,
            parts.Port,
            parts.Name,
            parts.Username,
            parts.Password,
            parts.CaCertificatesPath,
        ];

        var hasConnectionString = !string.IsNullOrWhiteSpace(connectionString);
        var hasParts =
            HasSentinel(parts.Sentinel) || partValues.Any(part => !string.IsNullOrEmpty(part));

        var isInProcess = provider == InProcessCoordinationBuilderExtensions.ProviderName;
        if (isInProcess && (hasConnectionString || hasParts))
        {
            throw new InvalidOperationException(
                $"The coordination provider '{provider}' connects to nothing, but the connection string "
                    + $"'ConnectionStrings:{DefaultRegistration.ConnectionStringName}' or the "
                    + $"'{DefaultRegistration.ConnectionSectionName}' parts are configured; remove them or name a "
                    + "networked provider."
            );
        }

        var isResp = provider == RespCoordinationBuilderExtensions.ProviderName;
        var isPostgreSql = provider == PostgreSqlCoordinationBuilderExtensions.ProviderName;
        if (!isResp && !isPostgreSql)
            return new CoordinationConnection(null, null, null);

        if (hasConnectionString && hasParts)
        {
            throw new InvalidOperationException(
                $"The connection string 'ConnectionStrings:{DefaultRegistration.ConnectionStringName}' and the "
                    + $"'{DefaultRegistration.ConnectionSectionName}' parts are both configured; configure exactly "
                    + "one of them."
            );
        }

        if (hasConnectionString)
            return new CoordinationConnection(connectionString, null, null);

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
            var respCertificateValidation = CreateRespCertificateValidation(
                parts.CaCertificatesPath
            );
            if (respCertificateValidation is not null)
                respOptions.CertificateValidation += respCertificateValidation;

            return new CoordinationConnection(null, respOptions, respCertificateValidation);
        }

        var postgreSqlConnectionString = CreatePostgreSqlConnectionString(parts);
        return new CoordinationConnection(postgreSqlConnectionString, null, null);
    }

    /// <summary>
    /// Creates the check of the certificate of the <c>resp</c> server, and of each Sentinel, against the authorities in
    /// <paramref name="caCertificatesPath"/>, which reads the file on each connection, so a rotated authority reaches a
    /// running host.
    /// </summary>
    /// <param name="caCertificatesPath">The path of the PEM file of the authorities, or <see langword="null"/>.</param>
    /// <returns>The check, or <see langword="null"/> when no path is set, so the authorities the pod trusts
    /// apply.</returns>
    private static RemoteCertificateValidationCallback? CreateRespCertificateValidation(
        string? caCertificatesPath
    )
    {
        if (string.IsNullOrEmpty(caCertificatesPath))
            return null;

        return (_, certificate, _, errors) =>
            IsTrustedServerCertificate(caCertificatesPath, certificate, errors);
    }

    /// <summary>
    /// Checks the server's certificate: it must name the server and chain to one of the authorities in
    /// <paramref name="caCertificatesPath"/>, and the authorities the pod trusts otherwise are not consulted.
    /// </summary>
    /// <param name="caCertificatesPath">The path of the PEM file of the authorities.</param>
    /// <param name="certificate">The server's certificate.</param>
    /// <param name="errors">The errors TLS found, of which only a missing certificate or a name that differs from the
    /// server's counts, since the chain is built again against the authorities.</param>
    /// <returns><see langword="true"/> when the certificate is trusted.</returns>
    private static bool IsTrustedServerCertificate(
        string caCertificatesPath,
        X509Certificate? certificate,
        SslPolicyErrors errors
    )
    {
        const SslPolicyErrors refused =
            SslPolicyErrors.RemoteCertificateNotAvailable
            | SslPolicyErrors.RemoteCertificateNameMismatch;
        if (certificate is null || (errors & refused) != 0)
            return false;

        var authorities = new X509Certificate2Collection();
        try
        {
            authorities.ImportFromPemFile(caCertificatesPath);

            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            chain.ChainPolicy.CustomTrustStore.AddRange(authorities);

            using var serverCertificate = new X509Certificate2(certificate);
            return chain.Build(serverCertificate);
        }
        finally
        {
            foreach (var authority in authorities)
                authority.Dispose();
        }
    }

    /// <summary>
    /// Whether any part of the Sentinels is set.
    /// </summary>
    /// <param name="sentinel">The parts of the Sentinels.</param>
    /// <returns><see langword="true"/> when a part is set.</returns>
    private static bool HasSentinel(CoordinationSentinelParts sentinel) =>
        sentinel.Addresses.Count > 0
        || !string.IsNullOrEmpty(sentinel.ServiceName)
        || !string.IsNullOrEmpty(sentinel.Username)
        || !string.IsNullOrEmpty(sentinel.Password);

    /// <summary>
    /// Assembles the <c>resp</c> provider's options from the parts: the host and port, or the Sentinels that name them,
    /// the optional user name and password, and TLS.
    /// </summary>
    /// <param name="parts">The parts.</param>
    /// <returns>The options.</returns>
    /// <exception cref="InvalidOperationException">The host is missing, the database is set, the port is not a number
    /// from 1 to 65535, or the Sentinels are incomplete, hold an address that is not valid or are set beside the host
    /// or the port.</exception>
    private static ConfigurationOptions CreateRespOptions(CoordinationConnectionParts parts)
    {
        if (!string.IsNullOrEmpty(parts.Name))
        {
            throw new InvalidOperationException(
                $"The '{DefaultRegistration.ConnectionSectionName}:{nameof(CoordinationConnectionParts.Name)}' "
                    + $"value is set, but the coordination provider '{RespCoordinationBuilderExtensions.ProviderName}' "
                    + "takes no database."
            );
        }

        // The connection to a server that the parts name returns while the server is unreachable and retries in the
        // background. The provider probes the server when the host starts, so the start fails while the server does not
        // answer.
        var options = new ConfigurationOptions
        {
            AbortOnConnectFail = false,
            Ssl = true,
            User = string.IsNullOrEmpty(parts.Username) ? null : parts.Username,
            Password = string.IsNullOrEmpty(parts.Password) ? null : parts.Password,
        };

        if (HasSentinel(parts.Sentinel))
        {
            AddSentinels(options, parts);
            return options;
        }

        if (string.IsNullOrEmpty(parts.Host))
        {
            throw new InvalidOperationException(
                $"The '{DefaultRegistration.ConnectionSectionName}' parts are incomplete; set "
                    + $"{DefaultRegistration.ConnectionSectionName}:{nameof(CoordinationConnectionParts.Host)}, or "
                    + $"{SentinelSectionName} for a server that Sentinels name."
            );
        }

        var port = ParsePort(parts.Port) ?? DefaultRespPort;
        options.EndPoints.Add(parts.Host, port);

        return options;
    }

    /// <summary>
    /// Adds the Sentinels to the <c>resp</c> provider's options: their addresses, the service they monitor and their
    /// own credentials.
    /// </summary>
    /// <param name="options">The options.</param>
    /// <param name="parts">The parts.</param>
    /// <exception cref="InvalidOperationException">The host or the port is set too, the addresses or the service name
    /// are missing, or an address is not valid.</exception>
    private static void AddSentinels(
        ConfigurationOptions options,
        CoordinationConnectionParts parts
    )
    {
        if (!string.IsNullOrEmpty(parts.Host) || !string.IsNullOrEmpty(parts.Port))
        {
            throw new InvalidOperationException(
                $"The '{SentinelSectionName}' values are set beside "
                    + $"{DefaultRegistration.ConnectionSectionName}:{nameof(CoordinationConnectionParts.Host)} or "
                    + $"{DefaultRegistration.ConnectionSectionName}:{nameof(CoordinationConnectionParts.Port)}; the "
                    + "Sentinels name the server, so configure exactly one of them."
            );
        }

        var sentinel = parts.Sentinel;
        List<string>? missing = null;
        if (sentinel.Addresses.Count == 0)
            (missing ??= []).Add(nameof(CoordinationSentinelParts.Addresses));
        if (string.IsNullOrEmpty(sentinel.ServiceName))
            (missing ??= []).Add(nameof(CoordinationSentinelParts.ServiceName));
        if (missing is not null)
        {
            var missingPaths = missing.Select(part => $"{SentinelSectionName}:{part}");
            var missingParts = string.Join(", ", missingPaths);
            throw new InvalidOperationException(
                $"The '{SentinelSectionName}' values are incomplete; set {missingParts}."
            );
        }

        for (var index = 0; index < sentinel.Addresses.Count; index++)
        {
            var path =
                $"{SentinelSectionName}:{nameof(CoordinationSentinelParts.Addresses)}:{index}";
            var endPoint =
                ParseSentinelAddress(sentinel.Addresses[index])
                ?? throw new InvalidOperationException(
                    $"The '{path}' value is not a host name or an IP address with an optional port from 1 to 65535."
                );

            // An address that is set twice names one Sentinel.
            options.EndPoints.TryAdd(endPoint);
        }

        options.ServiceName = sentinel.ServiceName;

        // When the Sentinels name no primary, StackExchange.Redis connects a connection that may fail to connect to the
        // Sentinels' own addresses, with the server's credentials. One that aborts instead throws, so the server's
        // password reaches only a server.
        options.AbortOnConnectFail = true;

        // StackExchange.Redis sends the server's credentials to the Sentinels when theirs are null. An empty value
        // sends none, so the server's password reaches only the server.
        options.SentinelUser = sentinel.Username ?? "";
        options.SentinelPassword = sentinel.Password ?? "";
    }

    /// <summary>
    /// Parses the address of a Sentinel.
    /// </summary>
    /// <param name="address">The address: a host name or an IP address, with an optional port.</param>
    /// <returns>The end point, or <see langword="null"/> when the address is not valid.</returns>
    private static EndPoint? ParseSentinelAddress(string address)
    {
        // The colons of an IPv6 address are not a port's, unless brackets close the address before the last one.
        var separator = address.LastIndexOf(':');
        var hasPort =
            separator > 0 && (address.IndexOf(':') == separator || address[separator - 1] == ']');
        var host = hasPort ? address[..separator] : address;
        var port = DefaultSentinelPort;
        var portText = hasPort ? address.AsSpan(separator + 1) : default;
        if (hasPort && !TryParsePort(portText, out port))
            return null;

        if (IPAddress.TryParse(host, out var ipAddress))
        {
            // The parser reads forms such as "10.0.0" and "010.0.0.1" as other IPv4 addresses, so an IPv4 address is
            // written as it reads. An IPv6 address has many written forms of its own.
            var isAsWritten =
                ipAddress.AddressFamily == AddressFamily.InterNetworkV6
                || ipAddress.ToString() == host;
            return isAsWritten ? new IPEndPoint(ipAddress, port) : null;
        }

        return Uri.CheckHostName(host) == UriHostNameType.Dns ? new DnsEndPoint(host, port) : null;
    }

    /// <summary>
    /// Assembles the <c>postgresql</c> provider's Npgsql connection string from the parts, with
    /// <c>SSL Mode=VerifyFull</c> and, when <c>CaCertificatesPath</c> is set, that file as its <c>Root Certificate</c>.
    /// </summary>
    /// <param name="parts">The parts.</param>
    /// <returns>The connection string.</returns>
    /// <exception cref="InvalidOperationException">The Sentinels are set, the host, database, user name or password is
    /// missing, or the port is not a number from 1 to 65535.</exception>
    private static string CreatePostgreSqlConnectionString(CoordinationConnectionParts parts)
    {
        if (HasSentinel(parts.Sentinel))
        {
            throw new InvalidOperationException(
                $"The '{SentinelSectionName}' values are set, but the coordination provider "
                    + $"'{PostgreSqlCoordinationBuilderExtensions.ProviderName}' connects through no Sentinels."
            );
        }

        List<string>? missing = null;
        if (string.IsNullOrEmpty(parts.Host))
            (missing ??= []).Add(nameof(CoordinationConnectionParts.Host));
        if (string.IsNullOrEmpty(parts.Name))
            (missing ??= []).Add(nameof(CoordinationConnectionParts.Name));
        if (string.IsNullOrEmpty(parts.Username))
            (missing ??= []).Add(nameof(CoordinationConnectionParts.Username));
        if (string.IsNullOrEmpty(parts.Password))
            (missing ??= []).Add(nameof(CoordinationConnectionParts.Password));
        if (missing is not null)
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

        if (!string.IsNullOrEmpty(parts.CaCertificatesPath))
            builder["Root Certificate"] = parts.CaCertificatesPath;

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

        if (!TryParsePort(port, out var portNumber))
        {
            throw new InvalidOperationException(
                $"The '{DefaultRegistration.ConnectionSectionName}:{nameof(CoordinationConnectionParts.Port)}' "
                    + "value is not a port number from 1 to 65535."
            );
        }

        return portNumber;
    }

    /// <summary>
    /// Parses a TCP port.
    /// </summary>
    /// <param name="text">The text of the port.</param>
    /// <param name="port">The port, when the text is one.</param>
    /// <returns><see langword="true"/> when the text is a number from 1 to 65535.</returns>
    private static bool TryParsePort(ReadOnlySpan<char> text, out int port) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port)
        && port is >= 1 and <= 65535;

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
