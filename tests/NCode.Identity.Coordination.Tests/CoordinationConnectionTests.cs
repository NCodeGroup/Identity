// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Data.Common;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public class CoordinationConnectionTests
{
    private const string Password = "p,a=ss;w'o\"rd";

    private static IConfiguration CreateConfiguration(
        params IEnumerable<(string Key, string? Value)> values
    )
    {
        var pairs = values.Select(x => KeyValuePair.Create(x.Key, x.Value));
        return new ConfigurationBuilder().AddInMemoryCollection(pairs).Build();
    }

    #region Resolve Tests

    [Fact]
    public void Resolve_RespParts_AssemblesTlsOptionsThatKeepThePassword()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "valkey.example.com"),
            ("CoordinationConnection:Port", "6380"),
            ("CoordinationConnection:Username", "identity"),
            ("CoordinationConnection:Password", Password)
        );

        var connection = CoordinationConnection.Resolve(configuration, "resp");

        Assert.Null(connection.ConnectionString);
        var options = Assert.IsType<ConfigurationOptions>(connection.RespOptions);
        var singleEndPoint = Assert.Single(options.EndPoints);
        var endPoint = Assert.IsType<DnsEndPoint>(singleEndPoint);
        Assert.Equal("valkey.example.com", endPoint.Host);
        Assert.Equal(6380, endPoint.Port);
        Assert.True(options.Ssl);
        Assert.False(options.AbortOnConnectFail);
        Assert.Equal("identity", options.User);
        Assert.Equal(Password, options.Password);
    }

    [Fact]
    public void Resolve_RespPartsWithHostOnly_ConnectsToTheDefaultPortWithoutCredentials()
    {
        var configuration = CreateConfiguration(("CoordinationConnection:Host", "valkey"));

        var connection = CoordinationConnection.Resolve(configuration, "resp");

        var options = Assert.IsType<ConfigurationOptions>(connection.RespOptions);
        var singleEndPoint = Assert.Single(options.EndPoints);
        var endPoint = Assert.IsType<DnsEndPoint>(singleEndPoint);
        Assert.Equal(6379, endPoint.Port);
        Assert.True(options.Ssl);
        Assert.Null(options.User);
        Assert.Null(options.Password);
    }

    [Fact]
    public void Resolve_RespPartsWithSentinels_AssemblesTlsOptionsThatNameTheServiceAndEachSentinel()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Username", "identity"),
            ("CoordinationConnection:Password", Password),
            ("CoordinationConnection:Sentinel:Addresses:0", "sentinel-0.example.com:26380"),
            ("CoordinationConnection:Sentinel:Addresses:1", "sentinel-1.example.com"),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination"),
            ("CoordinationConnection:Sentinel:Username", "sentinel"),
            ("CoordinationConnection:Sentinel:Password", "s,e=n")
        );

        var connection = CoordinationConnection.Resolve(configuration, "resp");

        Assert.Null(connection.ConnectionString);
        var options = Assert.IsType<ConfigurationOptions>(connection.RespOptions);
        EndPoint[] expected =
        [
            new DnsEndPoint("sentinel-0.example.com", 26380),
            new DnsEndPoint("sentinel-1.example.com", 26379),
        ];
        Assert.Equal(expected, options.EndPoints);
        Assert.Equal("coordination", options.ServiceName);
        Assert.True(options.Ssl);
        Assert.True(options.AbortOnConnectFail);
        Assert.Equal("identity", options.User);
        Assert.Equal(Password, options.Password);
        Assert.Equal("sentinel", options.SentinelUser);
        Assert.Equal("s,e=n", options.SentinelPassword);
    }

    [Fact]
    public void Resolve_RespPartsWithSentinelsWithoutCredentials_KeepsTheServersCredentialsFromThem()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Username", "identity"),
            ("CoordinationConnection:Password", Password),
            ("CoordinationConnection:Sentinel:Addresses:0", "sentinel"),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination")
        );

        var connection = CoordinationConnection.Resolve(configuration, "resp");

        var options = Assert.IsType<ConfigurationOptions>(connection.RespOptions);
        Assert.Equal("identity", options.User);
        Assert.Equal(Password, options.Password);
        Assert.Equal("", options.SentinelUser);
        Assert.Equal("", options.SentinelPassword);
    }

    [Theory]
    [InlineData("10.0.0.4", "10.0.0.4", 26379)]
    [InlineData("10.0.0.4:1", "10.0.0.4", 1)]
    [InlineData("2001:db8::4", "2001:db8::4", 26379)]
    [InlineData("[2001:db8::4]", "2001:db8::4", 26379)]
    [InlineData("[2001:db8::4]:65535", "2001:db8::4", 65535)]
    public void Resolve_SentinelAtAnIpAddress_ConnectsToIt(string address, string ip, int port)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Sentinel:Addresses:0", address),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination")
        );

        var connection = CoordinationConnection.Resolve(configuration, "resp");

        var options = Assert.IsType<ConfigurationOptions>(connection.RespOptions);
        var endPoint = Assert.Single(options.EndPoints);
        var ipAddress = IPAddress.Parse(ip);
        var expected = new IPEndPoint(ipAddress, port);
        Assert.Equal(expected, endPoint);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(":26379")]
    [InlineData("sentinel:")]
    [InlineData("sentinel:0")]
    [InlineData("sentinel:65536")]
    [InlineData("sentinel:port")]
    [InlineData("rediss://sentinel:26379")]
    [InlineData("sentinel-0,sentinel-1")]
    [InlineData("10.0.0")]
    [InlineData("1")]
    [InlineData("10.0.0:26379")]
    [InlineData("010.0.0.1:26379")]
    public void Resolve_SentinelAddressNotValid_ThrowsNamingItsPath(string address)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Sentinel:Addresses:0", "sentinel"),
            ("CoordinationConnection:Sentinel:Addresses:1", address),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination")
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "resp")
        );

        Assert.Contains("'CoordinationConnection:Sentinel:Addresses:1'", exception.Message);
    }

    [Fact]
    public void Resolve_SentinelAddressSetTwice_ConnectsToItOnce()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Sentinel:Addresses:0", "sentinel"),
            ("CoordinationConnection:Sentinel:Addresses:1", "sentinel:26379"),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination")
        );

        var connection = CoordinationConnection.Resolve(configuration, "resp");

        var options = Assert.IsType<ConfigurationOptions>(connection.RespOptions);
        var endPoint = Assert.Single(options.EndPoints);
        var expected = new DnsEndPoint("sentinel", 26379);
        Assert.Equal(expected, endPoint);
    }

    [Theory]
    [InlineData("Addresses:0", "sentinel", "ServiceName")]
    [InlineData("ServiceName", "coordination", "Addresses")]
    [InlineData("Username", "sentinel", "Addresses")]
    [InlineData("Password", Password, "ServiceName")]
    public void Resolve_SentinelsIncomplete_ThrowsNamingTheMissingPart(
        string part,
        string value,
        string missing
    )
    {
        var configuration = CreateConfiguration(("CoordinationConnection:Sentinel:" + part, value));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "resp")
        );

        Assert.Contains("CoordinationConnection:Sentinel:" + missing, exception.Message);
        Assert.DoesNotContain(Password, exception.Message);
    }

    [Theory]
    [InlineData("Host", "valkey")]
    [InlineData("Port", "6379")]
    public void Resolve_SentinelsBesideTheServersAddress_ThrowsNamingBoth(string part, string value)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:" + part, value),
            ("CoordinationConnection:Sentinel:Addresses:0", "sentinel"),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination")
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "resp")
        );

        Assert.Contains("'CoordinationConnection:Sentinel'", exception.Message);
        Assert.Contains("CoordinationConnection:" + part, exception.Message);
    }

    [Fact]
    public void Resolve_SentinelsWithDatabase_Throws()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Name", "coordination"),
            ("CoordinationConnection:Sentinel:Addresses:0", "sentinel"),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination")
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "resp")
        );

        Assert.Contains("'CoordinationConnection:Name'", exception.Message);
    }

    [Fact]
    public void Resolve_PostgreSqlPartsWithSentinels_Throws()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "coordination-rw"),
            ("CoordinationConnection:Name", "coordination"),
            ("CoordinationConnection:Username", "identity"),
            ("CoordinationConnection:Password", Password),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination")
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "postgresql")
        );

        Assert.Contains("'CoordinationConnection:Sentinel'", exception.Message);
        Assert.Contains("'postgresql'", exception.Message);
    }

    [Theory]
    [InlineData("CoordinationConnection:Sentinel:Address", "sentinel")]
    [InlineData("CoordinationConnection:Sentinel:Addresses", "sentinel")]
    public void Resolve_SentinelKeyThatIsNoPart_ThrowsNamingTheKey(string key, string value)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Sentinel:Addresses:0", "sentinel"),
            ("CoordinationConnection:Sentinel:ServiceName", "coordination"),
            (key, value)
        );

        var exception = Assert.ThrowsAny<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "resp")
        );

        Assert.Contains($"'{key}':", exception.Message);
    }

    [Fact]
    public void Resolve_PostgreSqlParts_AssemblesAVerifiedConnectionStringThatKeepsThePassword()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "coordination-rw"),
            ("CoordinationConnection:Port", "5433"),
            ("CoordinationConnection:Name", "coordination"),
            ("CoordinationConnection:Username", "identity"),
            ("CoordinationConnection:Password", Password)
        );

        var connection = CoordinationConnection.Resolve(configuration, "postgresql");

        Assert.Null(connection.RespOptions);
        var builder = new DbConnectionStringBuilder
        {
            ConnectionString = connection.ConnectionString,
        };
        Assert.Equal("coordination-rw", builder["Host"]);
        Assert.Equal("5433", builder["Port"]);
        Assert.Equal("coordination", builder["Database"]);
        Assert.Equal("identity", builder["Username"]);
        Assert.Equal(Password, builder["Password"]);
        Assert.Equal("VerifyFull", builder["SSL Mode"]);
    }

    [Theory]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public void Resolve_ConnectionString_KeepsIt(string provider)
    {
        var configuration = CreateConfiguration(
            ("ConnectionStrings:coordination", "server.example.com:6380,ssl=true")
        );

        var connection = CoordinationConnection.Resolve(configuration, provider);

        Assert.Equal("server.example.com:6380,ssl=true", connection.ConnectionString);
        Assert.Null(connection.RespOptions);
    }

    [Theory]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public void Resolve_BothForms_ThrowsNamingBoth(string provider)
    {
        var configuration = CreateConfiguration(
            ("ConnectionStrings:coordination", "server.example.com"),
            ("CoordinationConnection:Host", "server.example.com")
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, provider)
        );

        Assert.Contains("'ConnectionStrings:coordination'", exception.Message);
        Assert.Contains("'CoordinationConnection'", exception.Message);
    }

    [Theory]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public void Resolve_NeitherForm_ThrowsNamingBoth(string provider)
    {
        var configuration = CreateConfiguration();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, provider)
        );

        Assert.Contains("'ConnectionStrings:coordination'", exception.Message);
        Assert.Contains("'CoordinationConnection'", exception.Message);
    }

    [Fact]
    public void Resolve_RespPartsWithoutHost_ThrowsNamingTheHost()
    {
        var configuration = CreateConfiguration(("CoordinationConnection:Password", Password));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "resp")
        );

        Assert.Contains("CoordinationConnection:Host", exception.Message);
        Assert.Contains("CoordinationConnection:Sentinel", exception.Message);
        Assert.DoesNotContain(Password, exception.Message);
    }

    [Fact]
    public void Resolve_RespPartsWithDatabase_Throws()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "valkey"),
            ("CoordinationConnection:Name", "coordination")
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "resp")
        );

        Assert.Contains("'CoordinationConnection:Name'", exception.Message);
    }

    [Fact]
    public void Resolve_PostgreSqlPartsIncomplete_ThrowsNamingEachMissingPart()
    {
        var configuration = CreateConfiguration(("CoordinationConnection:Password", Password));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "postgresql")
        );

        Assert.Contains("CoordinationConnection:Host", exception.Message);
        Assert.Contains("CoordinationConnection:Name", exception.Message);
        Assert.Contains("CoordinationConnection:Username", exception.Message);
        Assert.DoesNotContain(Password, exception.Message);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("port")]
    public void Resolve_RespPortOutOfRange_Throws(string port)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "server"),
            ("CoordinationConnection:Port", port)
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "resp")
        );

        Assert.Contains("'CoordinationConnection:Port'", exception.Message);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("65535", 65535)]
    public void Resolve_RespPortAtAnEdgeOfTheRange_ConnectsToIt(string port, int expected)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "server"),
            ("CoordinationConnection:Port", port)
        );

        var connection = CoordinationConnection.Resolve(configuration, "resp");

        var options = Assert.IsType<ConfigurationOptions>(connection.RespOptions);
        var singleEndPoint = Assert.Single(options.EndPoints);
        var endPoint = Assert.IsType<DnsEndPoint>(singleEndPoint);
        Assert.Equal(expected, endPoint.Port);
    }

    [Fact]
    public void Resolve_PostgreSqlPortOutOfRange_Throws()
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "server"),
            ("CoordinationConnection:Port", "65536"),
            ("CoordinationConnection:Name", "coordination"),
            ("CoordinationConnection:Username", "identity"),
            ("CoordinationConnection:Password", Password)
        );

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "postgresql")
        );

        Assert.Contains("'CoordinationConnection:Port'", exception.Message);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("65535")]
    public void Resolve_PostgreSqlPortAtAnEdgeOfTheRange_ConnectsToIt(string port)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "server"),
            ("CoordinationConnection:Port", port),
            ("CoordinationConnection:Name", "coordination"),
            ("CoordinationConnection:Username", "identity"),
            ("CoordinationConnection:Password", Password)
        );

        var connection = CoordinationConnection.Resolve(configuration, "postgresql");

        var builder = new DbConnectionStringBuilder
        {
            ConnectionString = connection.ConnectionString,
        };
        Assert.Equal(port, builder["Port"]);
    }

    [Theory]
    [InlineData("in-process")]
    [InlineData("resp")]
    public void Resolve_UnknownPart_Throws(string provider)
    {
        var configuration = CreateConfiguration(
            ("CoordinationConnection:Host", "server"),
            ("CoordinationConnection:Database", "coordination")
        );

        var exception = Assert.ThrowsAny<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, provider)
        );

        Assert.Contains("Database", exception.Message);
    }

    [Theory]
    [InlineData("ConnectionStrings:coordination")]
    [InlineData("CoordinationConnection:Host")]
    [InlineData("CoordinationConnection:Sentinel:Addresses:0")]
    public void Resolve_InProcessWithAConnection_ThrowsNamingBothForms(string key)
    {
        var configuration = CreateConfiguration((key, "server.example.com"));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CoordinationConnection.Resolve(configuration, "in-process")
        );

        Assert.Contains("'in-process'", exception.Message);
        Assert.Contains("'ConnectionStrings:coordination'", exception.Message);
        Assert.Contains("'CoordinationConnection'", exception.Message);
        Assert.DoesNotContain("server.example.com", exception.Message);
    }

    [Fact]
    public void Resolve_InProcessWithoutAConnection_HoldsNothing()
    {
        var configuration = CreateConfiguration();

        var connection = CoordinationConnection.Resolve(configuration, "in-process");

        Assert.Null(connection.ConnectionString);
        Assert.Null(connection.RespOptions);
    }

    [Fact]
    public void Resolve_ProviderTheHostRegisters_IgnoresTheConnection()
    {
        var configuration = CreateConfiguration(
            ("ConnectionStrings:coordination", "server.example.com"),
            ("CoordinationConnection:Host", "server.example.com")
        );

        var connection = CoordinationConnection.Resolve(configuration, "custom");

        Assert.Null(connection.ConnectionString);
        Assert.Null(connection.RespOptions);
    }

    #endregion

    #region Register Tests

    [Fact]
    public void Register_RespParts_RegistersTheKeyedConnectionTheServiceProviderOwns()
    {
        var configuration = CreateConfiguration(("CoordinationConnection:Host", "valkey"));
        var connection = CoordinationConnection.Resolve(configuration, "resp");
        var serviceCollection = new ServiceCollection();

        connection.Register(serviceCollection);

        var descriptor = Assert.Single(serviceCollection);
        Assert.Equal(typeof(IConnectionMultiplexer), descriptor.ServiceType);
        Assert.Equal(DefaultRegistration.ConnectionStringName, descriptor.ServiceKey);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
    }

    [Fact]
    public void Register_ConnectionString_RegistersNothing()
    {
        var configuration = CreateConfiguration(
            ("ConnectionStrings:coordination", "valkey:6379,ssl=true")
        );
        var connection = CoordinationConnection.Resolve(configuration, "resp");
        var serviceCollection = new ServiceCollection();

        connection.Register(serviceCollection);

        Assert.Empty(serviceCollection);
    }

    #endregion
}
