// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Data.Common;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public sealed class CoordinationConnectionTrustTests : IDisposable
{
    private DirectoryInfo Folder { get; } =
        Directory.CreateTempSubdirectory("coordination-connection-trust");

    public void Dispose() => Folder.Delete(recursive: true);

    private string WriteAuthorities(params IEnumerable<X509Certificate2> authorities)
    {
        var name = Guid.NewGuid().ToString("N");
        var path = Path.Combine(Folder.FullName, name + ".pem");
        var certificates = authorities.Select(x => x.ExportCertificatePem());
        var pem = string.Join('\n', certificates);
        var encoding = new UTF8Encoding(false, true);
        File.WriteAllText(path, pem, encoding);
        return path;
    }

    private static IConfiguration CreateConfiguration(
        params IEnumerable<(string Key, string? Value)> values
    )
    {
        var pairs = values.Select(x => KeyValuePair.Create(x.Key, x.Value));
        return new ConfigurationBuilder().AddInMemoryCollection(pairs).Build();
    }

    private static X509Certificate2 CreateAuthority(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        var constraints = new X509BasicConstraintsExtension(true, false, 0, true);
        request.CertificateExtensions.Add(constraints);
        var usage = new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true);
        request.CertificateExtensions.Add(usage);
        var now = DateTimeOffset.UtcNow;
        var notBefore = now.AddMinutes(-5);
        var notAfter = now.AddHours(1);
        return request.CreateSelfSigned(notBefore, notAfter);
    }

    private static X509Certificate2 CreateServerCertificate(X509Certificate2 authority)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=valkey", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("valkey");
        var nameExtension = names.Build();
        request.CertificateExtensions.Add(nameExtension);
        var serverAuth = new Oid("1.3.6.1.5.5.7.3.1");
        var usages = new X509EnhancedKeyUsageExtension([serverAuth], false);
        request.CertificateExtensions.Add(usages);
        var now = DateTimeOffset.UtcNow;
        var notBefore = now.AddMinutes(-1);
        var notAfter = now.AddMinutes(30);
        var serial = RandomNumberGenerator.GetBytes(8);
        return request.Create(authority, notBefore, notAfter, serial);
    }

    private static RemoteCertificateValidationCallback ResolveRespValidation(string path)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "valkey"),
            ("CoordinationConnection:CaCertificatesPath", path)
        );
        var connection = CoordinationConnection.Resolve(configuration, "resp");
        return Assert.IsType<RemoteCertificateValidationCallback>(
            connection.RespCertificateValidation
        );
    }

    private static RemoteCertificateValidationCallback ResolveSentinelValidation(string path)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:CaCertificatesPath", path),
            ("CoordinationConnection:Sentinel:Addresses:0", "sentinel"),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination")
        );
        var connection = CoordinationConnection.Resolve(configuration, "resp");
        return Assert.IsType<RemoteCertificateValidationCallback>(
            connection.RespCertificateValidation
        );
    }

    #region Resolve Tests

    [Fact]
    public void Resolve_RespPartsWithCaCertificatesPath_TrustsACertificateFromThoseAuthorities()
    {
        using var other = CreateAuthority("CN=other-ca");
        using var authority = CreateAuthority("CN=coordination-ca");
        using var server = CreateServerCertificate(authority);
        var path = WriteAuthorities(other, authority);
        var validation = ResolveRespValidation(path);

        var trusted = validation(this, server, null, SslPolicyErrors.RemoteCertificateChainErrors);

        Assert.True(trusted);
    }

    [Fact]
    public void Resolve_RespPartsWithCaCertificatesPath_RefusesACertificateFromAnotherAuthority()
    {
        using var authority = CreateAuthority("CN=coordination-ca");
        using var other = CreateAuthority("CN=other-ca");
        using var server = CreateServerCertificate(authority);
        var path = WriteAuthorities(other);
        var validation = ResolveRespValidation(path);

        var trusted = validation(this, server, null, SslPolicyErrors.RemoteCertificateChainErrors);

        Assert.False(trusted);
    }

    [Fact]
    public void Resolve_RespPartsWithCaCertificatesPath_RefusesACertificateForAnotherName()
    {
        using var authority = CreateAuthority("CN=coordination-ca");
        using var server = CreateServerCertificate(authority);
        var path = WriteAuthorities(authority);
        var validation = ResolveRespValidation(path);

        var trusted = validation(this, server, null, SslPolicyErrors.RemoteCertificateNameMismatch);

        Assert.False(trusted);
    }

    [Fact]
    public void Resolve_RespPartsWithCaCertificatesPath_RefusesAMissingCertificate()
    {
        using var authority = CreateAuthority("CN=coordination-ca");
        var path = WriteAuthorities(authority);
        var validation = ResolveRespValidation(path);

        var trusted = validation(this, null, null, SslPolicyErrors.None);

        Assert.False(trusted);
    }

    [Fact]
    public void Resolve_RespPartsWithCaCertificatesPath_RefusesACertificateTlsReportsNotAvailable()
    {
        using var authority = CreateAuthority("CN=coordination-ca");
        using var server = CreateServerCertificate(authority);
        var path = WriteAuthorities(authority);
        var validation = ResolveRespValidation(path);

        var trusted = validation(this, server, null, SslPolicyErrors.RemoteCertificateNotAvailable);

        Assert.False(trusted);
    }

    [Fact]
    public void Resolve_RespPartsWithoutCaCertificatesPath_KeepsTheTrustOfThePod()
    {
        var configuration = CreateConfiguration(("CoordinationConnection:Host", "valkey"));

        var connection = CoordinationConnection.Resolve(configuration, "resp");

        Assert.Null(connection.RespCertificateValidation);
    }

    [Fact]
    public void Resolve_SentinelsWithCaCertificatesPath_TrustsACertificateFromThoseAuthorities()
    {
        using var authority = CreateAuthority("CN=coordination-ca");
        using var server = CreateServerCertificate(authority);
        var path = WriteAuthorities(authority);
        var validation = ResolveSentinelValidation(path);

        var trusted = validation(this, server, null, SslPolicyErrors.RemoteCertificateChainErrors);

        Assert.True(trusted);
    }

    [Fact]
    public void Resolve_SentinelsWithCaCertificatesPath_RefusesACertificateFromAnotherAuthority()
    {
        using var authority = CreateAuthority("CN=coordination-ca");
        using var other = CreateAuthority("CN=other-ca");
        using var server = CreateServerCertificate(authority);
        var path = WriteAuthorities(other);
        var validation = ResolveSentinelValidation(path);

        var trusted = validation(this, server, null, SslPolicyErrors.RemoteCertificateChainErrors);

        Assert.False(trusted);
    }

    [Fact]
    public void Resolve_PostgreSqlPartsWithCaCertificatesPath_SetsTheRootCertificate()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "coordination-rw"),
            ("CoordinationConnection:Name", "coordination"),
            ("CoordinationConnection:Username", "identity"),
            ("CoordinationConnection:Password", "password"),
            ("CoordinationConnection:CaCertificatesPath", "/etc/coordination-ca/ca.crt")
        );

        var connection = CoordinationConnection.Resolve(configuration, "postgresql");

        var builder = new DbConnectionStringBuilder
        {
            ConnectionString = connection.ConnectionString,
        };
        Assert.Equal("/etc/coordination-ca/ca.crt", builder["Root Certificate"]);
        Assert.Equal("VerifyFull", builder["SSL Mode"]);
        Assert.Null(connection.RespCertificateValidation);
    }

    [Theory]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public void Resolve_ConnectionStringWithCaCertificatesPath_ThrowsNamingBoth(string provider)
    {
        var configuration = CreateConfiguration(
            ("ConnectionStrings:coordination", "server.example.com"),
            ("CoordinationConnection:CaCertificatesPath", "/etc/coordination-ca/ca.crt")
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, provider)
        );

        Assert.Contains("'ConnectionStrings:coordination'", exception.Message);
        Assert.Contains("'CoordinationConnection'", exception.Message);
    }

    #endregion
}
