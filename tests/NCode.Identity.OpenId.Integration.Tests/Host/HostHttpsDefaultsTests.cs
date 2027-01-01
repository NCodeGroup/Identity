// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using NCode.Identity.AspNetCore.Options;
using NCode.Identity.OpenId.Host;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Host;

/// <summary>
/// Provides unit tests for the <see cref="HostHttpsDefaults"/> class.
/// </summary>
public class HostHttpsDefaultsTests
{
    #region Configure Tests

    [Fact]
    public void Configure_Always_AcceptsOnlyTls12AndTls13()
    {
        var https = new HttpsConnectionAdapterOptions();

        HostHttpsDefaults.Configure(https, new ProxyClientCertificateOptions());

        Assert.Equal(SslProtocols.Tls12 | SslProtocols.Tls13, https.SslProtocols);
    }

    [Fact]
    public void Configure_Always_AcceptsAnyClientCertificateAtTheHandshake()
    {
        var https = new HttpsConnectionAdapterOptions();

        HostHttpsDefaults.Configure(https, new ProxyClientCertificateOptions());

        Assert.NotNull(https.ClientCertificateValidation);
    }

    [Fact]
    public void Configure_Always_SetsTheAuthenticationCallback()
    {
        var https = new HttpsConnectionAdapterOptions();

        HostHttpsDefaults.Configure(https, new ProxyClientCertificateOptions());

        Assert.NotNull(https.OnAuthenticate);
    }

    [Fact]
    public void Configure_ProxyCertificateRequired_AsksForTheCertificateWithoutRequiringIt()
    {
        var https = new HttpsConnectionAdapterOptions();

        HostHttpsDefaults.Configure(https, new ProxyClientCertificateOptions { Required = true });

        Assert.Equal(ClientCertificateMode.AllowCertificate, https.ClientCertificateMode);
    }

    [Fact]
    public void Configure_ProxyCertificateNotRequired_LeavesTheClientCertificateModeAlone()
    {
        var https = new HttpsConnectionAdapterOptions();
        var mode = https.ClientCertificateMode;

        HostHttpsDefaults.Configure(https, new ProxyClientCertificateOptions());

        Assert.Equal(mode, https.ClientCertificateMode);
    }

    #endregion

    #region PermittedCipherSuites Tests

    [Fact]
    public void PermittedCipherSuites_Always_IsNotEmpty()
    {
        Assert.NotEmpty(HostHttpsDefaults.PermittedCipherSuites);
    }

    [Fact]
    public void PermittedCipherSuites_Always_ContainsOnlyAeadSuites()
    {
        foreach (var cipherSuite in HostHttpsDefaults.PermittedCipherSuites)
        {
            var name = cipherSuite.ToString();

            Assert.Contains("_GCM_", name);
        }
    }

    [Fact]
    public void PermittedCipherSuites_Always_ContainsOnlyTls13OrEphemeralEllipticCurveSuites()
    {
        foreach (var cipherSuite in HostHttpsDefaults.PermittedCipherSuites)
        {
            var name = cipherSuite.ToString();

            Assert.True(
                name.StartsWith("TLS_AES_", StringComparison.Ordinal)
                    || name.StartsWith("TLS_ECDHE_", StringComparison.Ordinal),
                name
            );
        }
    }

    #endregion

    #region OnAuthenticate Tests

    [Fact]
    public void OnAuthenticate_OnWindows_LeavesTheCipherSuitesPolicyNull()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var sslOptions = InvokeOnAuthenticate();

        Assert.Null(sslOptions.CipherSuitesPolicy);
    }

    [Fact]
    public void OnAuthenticate_OnOtherPlatforms_AssignsTheCipherSuitesPolicy()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var sslOptions = InvokeOnAuthenticate();

        Assert.NotNull(sslOptions.CipherSuitesPolicy);
    }

    [Fact]
    public async Task Handshake_OnOtherPlatforms_RefusesACipherSuiteOutsideThePermittedOnes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var certificate = CreateServerCertificate();

        var failure = await HandshakeAsync(
            certificate,
            TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256,
            CancellationToken.None
        );

        Assert.NotNull(failure);
    }

    [Fact]
    public async Task Handshake_OnOtherPlatforms_AcceptsAPermittedCipherSuite()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var certificate = CreateServerCertificate();

        var failure = await HandshakeAsync(
            certificate,
            TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
            CancellationToken.None
        );

        Assert.Null(failure);
    }

    private static X509Certificate2 CreateServerCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=localhost",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    // One TLS 1.2 handshake over loopback: the server takes the options the host's callback sets, and the client offers
    // only the given cipher suite and trusts only the test's certificate. Returns the client's failure, or null when
    // the handshake completes.
    [UnsupportedOSPlatform("windows")]
    private static async ValueTask<Exception?> HandshakeAsync(
        X509Certificate2 certificate,
        TlsCipherSuite offeredCipherSuite,
        CancellationToken cancellationToken
    )
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient();
        var connecting = client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
        using var server = await listener.AcceptTcpClientAsync(cancellationToken);
        await connecting;

        var serverOptions = InvokeOnAuthenticate();
        serverOptions.ServerCertificate = certificate;
        serverOptions.EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        await using var serverStream = new SslStream(server.GetStream());
        await using var clientStream = new SslStream(client.GetStream());
        var serverHandshake = serverStream.AuthenticateAsServerAsync(
            serverOptions,
            cancellationToken
        );
        var thumbprint = certificate.GetCertHashString();

        try
        {
            await clientStream.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = "localhost",
                    EnabledSslProtocols = SslProtocols.Tls12,
                    CipherSuitesPolicy = new CipherSuitesPolicy([offeredCipherSuite]),
                    RemoteCertificateValidationCallback = (_, presented, _, _) =>
                        presented is not null
                        && string.Equals(
                            presented.GetCertHashString(),
                            thumbprint,
                            StringComparison.Ordinal
                        ),
                },
                cancellationToken
            );
            await serverHandshake;
            return null;
        }
        catch (Exception exception) when (exception is AuthenticationException or IOException)
        {
            // The server's handshake ends with the client's, or once the client's stream closes: it is awaited so its
            // failure is observed, and the client's failure is the one returned.
            await clientStream.DisposeAsync();
            await serverHandshake.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return exception;
        }
    }

    private static SslServerAuthenticationOptions InvokeOnAuthenticate()
    {
        var https = new HttpsConnectionAdapterOptions();
        HostHttpsDefaults.Configure(https, new ProxyClientCertificateOptions());

        var onAuthenticate = https.OnAuthenticate;
        Assert.NotNull(onAuthenticate);

        var sslOptions = new SslServerAuthenticationOptions();
        onAuthenticate(null!, sslOptions);
        return sslOptions;
    }

    #endregion
}
