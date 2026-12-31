// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using NCode.Buffers;
using NCode.Identity.EndToEnd.TestSupport;
using Xunit;

namespace NCode.Identity.Coordination.EndToEnd.Tests.Infrastructure;

/// <summary>
/// A Valkey primary, its replica and three Sentinels that monitor them, in one container. Each serves only TLS, under a
/// certificate that no machine trusts, and the servers and the Sentinels each require a password of their own. Each
/// listens on a host port reserved before it starts and published as itself, and each is announced as <c>localhost</c>,
/// so the addresses the Sentinels announce reach the test host.
/// </summary>
public sealed class SentinelContainerFixture : IAsyncLifetime
{
    private const string Image =
        "valkey/valkey:9.2.0@sha256:1c2b25b09f354c66fe994733acdf12fcfd4bdf6f3bd92b88a93a70378d884056";

    /// <summary>
    /// The name of the service the Sentinels monitor.
    /// </summary>
    public const string ServiceName = "coordination";

    private const string Host = "localhost";
    private const int SentinelCount = 3;
    private const string CertificateFile = "/tls/tls.crt";
    private const string PrivateKeyFile = "/tls/tls.key";
    private const string PrimaryProcessFile = "/data/primary.pid";
    private const string ReadyMessage = "Sentinels ready";

    private static List<int> ReservePorts(int count)
    {
        HashSet<int> ports = [];
        while (ports.Count < count)
        {
            var port = LoopbackPort.Reserve();
            ports.Add(port);
        }

        return [.. ports];
    }

    private static InvalidOperationException NotInitialized() =>
        new("The Sentinel container is not started.");

    private IContainer? ContainerOrNull { get; set; }
    private DirectoryInfo Folder { get; } =
        Directory.CreateTempSubdirectory("coordination-sentinel");
    private int PrimaryPort { get; set; }
    private int ReplicaPort { get; set; }
    private List<int> SentinelPorts { get; } = [];

    /// <summary>
    /// Gets the password of the primary and its replica.
    /// </summary>
    public string Password { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Gets the password of the Sentinels.
    /// </summary>
    public string SentinelPassword { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Gets the path of the PEM file of the authority that signs every certificate in the container.
    /// </summary>
    public string CaCertificatesPath => Path.Combine(Folder.FullName, "ca.crt");

    /// <summary>
    /// Gets the address of each Sentinel, its host and port.
    /// </summary>
    public IEnumerable<string> SentinelAddresses => SentinelPorts.Select(port => $"{Host}:{port}");

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        using var certificate = TestCertificate.Create();
        var certificateBytes = SecureEncoding.UTF8.GetBytes(certificate.CertificatePem);
        var privateKeyBytes = SecureEncoding.UTF8.GetBytes(certificate.PrivateKeyPem);
        await File.WriteAllBytesAsync(CaCertificatesPath, certificateBytes);

        var ports = ReservePorts(2 + SentinelCount);
        PrimaryPort = ports[0];
        ReplicaPort = ports[1];
        SentinelPorts.AddRange(ports[2..]);

        var script = CreateScript();
        var waitStrategy = Wait.ForUnixContainer().UntilMessageIsLogged(ReadyMessage);
        var builder = new ContainerBuilder(Image)
            .WithResourceMapping(certificateBytes, CertificateFile)
            .WithResourceMapping(privateKeyBytes, PrivateKeyFile)
            .WithEntrypoint("sh", "-c")
            .WithCommand(script)
            .WithWaitStrategy(waitStrategy);
        foreach (var port in ports)
        {
            builder = builder.WithPortBinding(port, port);
        }

        var container = builder.Build();
        ContainerOrNull = container;
        await container.StartAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (ContainerOrNull is not null)
        {
            await ContainerOrNull.DisposeAsync();
        }

        Folder.Delete(recursive: true);
    }

    /// <summary>
    /// Kills the primary's process, as a crash does, so the Sentinels promote the replica.
    /// </summary>
    /// <param name="cancellationToken">The token that cancels the kill.</param>
    /// <returns>A task that completes when the process is gone.</returns>
    public async ValueTask KillPrimaryAsync(CancellationToken cancellationToken)
    {
        var container = ContainerOrNull ?? throw NotInitialized();
        List<string> command = ["sh", "-c", $"kill -KILL $(cat {PrimaryProcessFile})"];
        var result = await container.ExecAsync(command, cancellationToken);
        Assert.Equal(0, result.ExitCode);
    }

    /// <summary>
    /// Reads the access control log of each Sentinel, which records each authentication and command it refused.
    /// </summary>
    /// <param name="cancellationToken">The token that cancels the read.</param>
    /// <returns>The entries of every Sentinel's log, empty when none refused anything.</returns>
    public async ValueTask<string> ReadSentinelRefusalsAsync(CancellationToken cancellationToken)
    {
        var container = ContainerOrNull ?? throw NotInitialized();
        List<string> entries = [];
        foreach (var port in SentinelPorts)
        {
            List<string> command = ["sh", "-c", $"{SentinelClient(port)} acl log"];
            var result = await container.ExecAsync(command, cancellationToken);
            Assert.Equal(0, result.ExitCode);
            entries.Add(result.Stdout.Trim());
        }

        return string.Concat(entries);
    }

    /// <summary>
    /// Gets the command line that calls the Sentinel on a port from inside the container.
    /// </summary>
    private string SentinelClient(int port) =>
        $"valkey-cli --tls --cacert {CertificateFile} -h {Host} -p {port} -a {SentinelPassword} --no-auth-warning";

    /// <summary>
    /// Creates the shell script that starts the primary, the replica and each Sentinel, whose configuration file it can
    /// rewrite, and prints <see cref="ReadyMessage"/> once every Sentinel sees the replica and the other Sentinels.
    /// </summary>
    private string CreateScript()
    {
        const string tls =
            "--port 0 --tls-replication yes --tls-auth-clients no "
            + $"--tls-cert-file {CertificateFile} --tls-key-file {PrivateKeyFile} --tls-ca-cert-file {CertificateFile}";
        var server =
            $"{tls} --requirepass {Password} --masterauth {Password} --save '' --daemonize yes "
            + $"--repl-diskless-sync-delay 0 --replica-announce-ip {Host}";
        List<string> commands =
        [
            "set -e",
            $"valkey-server --tls-port {PrimaryPort} {server} --pidfile {PrimaryProcessFile}",
            $"valkey-server --tls-port {ReplicaPort} {server} --replicaof {Host} {PrimaryPort}",
        ];
        foreach (var port in SentinelPorts)
        {
            var file = $"/data/{port}.conf";
            string[] lines =
            [
                $"requirepass {SentinelPassword}",
                $"sentinel sentinel-pass {SentinelPassword}",
                "sentinel resolve-hostnames yes",
                "sentinel announce-hostnames yes",
                $"sentinel announce-ip {Host}",
                $"sentinel announce-port {port}",
                $"sentinel monitor {ServiceName} {Host} {PrimaryPort} 2",
                $"sentinel auth-pass {ServiceName} {Password}",
                $"sentinel down-after-milliseconds {ServiceName} 1000",
                $"sentinel failover-timeout {ServiceName} 10000",
            ];
            var arguments = string.Join(' ', lines.Select(line => $"'{line}'"));
            commands.Add($"printf '%s\\n' {arguments} > {file}");
            commands.Add($"valkey-sentinel {file} --tls-port {port} {tls} --daemonize yes");
        }

        foreach (var port in SentinelPorts)
        {
            var client = SentinelClient(port);
            commands.Add(
                $"until {client} info sentinel | grep -q 'slaves=1,sentinels={SentinelCount}'; do sleep 0.1; done"
            );
        }

        commands.Add($"echo '{ReadyMessage}'");
        commands.Add("exec sleep infinity");
        return string.Join('\n', commands);
    }
}
