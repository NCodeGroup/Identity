// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Client.Options;
using NCode.Identity.OpenId.Connections.OpenIdConnect.Logging;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Settings;
using NCode.Jose;
using NCode.Jwt;
using NCode.Secrets;
using Xunit;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Tests;

public sealed class OpenIdConnectProviderTests : BaseTests, IAsyncLifetime
{
    private const string Issuer = "https://idp.example.test";

    private FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UnixEpoch);

    private ProviderHandler Handler { get; } = new();

    private Mock<ILogger<OpenIdConnectProvider>> MockLogger { get; }

    public OpenIdConnectProviderTests()
    {
        MockLogger = CreateStrictMock<ILogger<OpenIdConnectProvider>>();
    }

    private void ExpectUnreachable(string reason)
    {
        MockLogger.Setup(x => x.IsEnabled(LogLevel.Warning)).Returns(true).Verifiable();
        MockLogger
            .Setup(x =>
                x.Log(
                    LogLevel.Warning,
                    It.Is<EventId>(eventId => eventId.Id == EventIds.ProviderUnreachable),
                    It.Is<It.IsAnyType>(
                        (state, _) => $"{state}".EndsWith($": {reason}.", StringComparison.Ordinal)
                    ),
                    It.IsAny<Exception?>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                )
            )
            .Verifiable(Times.Once);
    }

    private ServiceProvider? Provider { get; set; }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (Provider is not null)
            await Provider.DisposeAsync();
    }

    private OpenIdConnectProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(TimeProvider);
        services.AddSecretsLibrary().AddJoseLibrary().AddJwtLibrary().AddOpenIdClientLibrary();
        services.Configure<OpenIdClientOptions>(options =>
            options.RetryDelay = TimeSpan.FromMilliseconds(1)
        );
        services
            .AddHttpClient(OpenIdClientDefaults.UpstreamHttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => Handler);
        Provider = services.BuildServiceProvider();

        return new OpenIdConnectProvider(
            Provider.GetRequiredService<IProviderMetadataResolver>(),
            Provider.GetRequiredService<IProviderKeySetResolver>(),
            CreateStrictMock<IConnectionCredentialProvider>().Object,
            MockLogger.Object
        );
    }

    private static OpenIdConnectConnectionOptions CreateOptions() =>
        new()
        {
            Issuer = Issuer,
            ClientId = "client-1",
            ClientAuthenticationMethod = OpenIdProtocol
                .ClientAuthenticationMethods
                .ClientSecretBasic,
            Scopes = ["openid"],
            ClaimMapping = new ConnectionClaimMapping(),
        };

    private ResolvedConnection CreateConnection() =>
        new()
        {
            Connection = new ConnectionSignInProjection
            {
                TenantId = "acme",
                ConnectionId = "connection-1",
                Name = "corp",
                Strategy = "oidc",
                DisplayName = "Corp",
                IsEnabled = true,
                Options = JsonSerializer.Deserialize<JsonElement>("{}"),
                Settings = JsonSerializer.Deserialize<JsonElement>("{}"),
            },
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

    private static string CreateDocument(string issuer = Issuer) =>
        $$"""
            {
              "issuer": "{{issuer}}",
              "authorization_endpoint": "{{Issuer}}/authorize",
              "token_endpoint": "{{Issuer}}/token",
              "jwks_uri": "{{Issuer}}/jwks"
            }
            """;

    private static string CreateKeySet()
    {
        using var rsa = RSA.Create(2048);
        var parameters = rsa.ExportParameters(includePrivateParameters: false);
        var modulus =
            parameters.Modulus ?? throw new InvalidOperationException("The key has no modulus.");
        var exponent =
            parameters.Exponent ?? throw new InvalidOperationException("The key has no exponent.");
        var jwk = new Dictionary<string, object>
        {
            ["kty"] = "RSA",
            ["kid"] = "k1",
            ["use"] = "sig",
            ["n"] = BinaryTextEncoding.EncodeToString(modulus, BinaryTextFormat.Base64UrlStrict),
            ["e"] = BinaryTextEncoding.EncodeToString(exponent, BinaryTextFormat.Base64UrlStrict),
        };
        return JsonSerializer.Serialize(
            new Dictionary<string, object> { ["keys"] = new[] { jwk } }
        );
    }

    #region GetMetadataOrDefaultAsync Tests

    [Fact]
    public async Task GetMetadataOrDefaultAsync_WhenTheProviderAnswers_ReturnsTheMetadata()
    {
        Handler.Respond = _ => Json(HttpStatusCode.OK, CreateDocument());
        var provider = CreateProvider();

        var metadata = await provider.GetMetadataOrDefaultAsync(
            CreateConnection(),
            CreateOptions(),
            CancellationToken.None
        );

        Assert.Equal(Issuer, metadata?.Issuer);
    }

    [Fact]
    public async Task GetMetadataOrDefaultAsync_WhenTheIssuerDiffers_ReturnsNullAndLogsIssuerMismatch()
    {
        ExpectUnreachable("issuer_mismatch");
        var mockResolver = CreateStrictMock<IProviderMetadataResolver>();
        mockResolver
            .Setup(x =>
                x.GetMetadataAsync(
                    Issuer,
                    OpenIdClientTransports.Upstream,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new OpenIdProviderMetadata { Issuer = "https://other.example.test" })
            .Verifiable();
        var provider = new OpenIdConnectProvider(
            mockResolver.Object,
            CreateStrictMock<IProviderKeySetResolver>().Object,
            CreateStrictMock<IConnectionCredentialProvider>().Object,
            MockLogger.Object
        );

        var metadata = await provider.GetMetadataOrDefaultAsync(
            CreateConnection(),
            CreateOptions(),
            CancellationToken.None
        );

        Assert.Null(metadata);
    }

    [Fact]
    public async Task GetMetadataOrDefaultAsync_WhenTheClientRefusesTheIssuer_ReturnsNullAndLogsInvalidMetadata()
    {
        ExpectUnreachable("invalid_metadata");
        var mockResolver = CreateStrictMock<IProviderMetadataResolver>();
        mockResolver
            .Setup(x =>
                x.GetMetadataAsync(
                    Issuer,
                    OpenIdClientTransports.Upstream,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(
                new ArgumentException("The authority is not an absolute https URL.", "authority")
            )
            .Verifiable();
        var provider = new OpenIdConnectProvider(
            mockResolver.Object,
            CreateStrictMock<IProviderKeySetResolver>().Object,
            CreateStrictMock<IConnectionCredentialProvider>().Object,
            MockLogger.Object
        );

        var metadata = await provider.GetMetadataOrDefaultAsync(
            CreateConnection(),
            CreateOptions(),
            CancellationToken.None
        );

        Assert.Null(metadata);
    }

    [Fact]
    public async Task GetMetadataOrDefaultAsync_WhenTheClientThrowsAnArgumentNullException_Rethrows()
    {
        var mockResolver = CreateStrictMock<IProviderMetadataResolver>();
        mockResolver
            .Setup(x =>
                x.GetMetadataAsync(
                    Issuer,
                    OpenIdClientTransports.Upstream,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new ArgumentNullException("authority"))
            .Verifiable();
        var provider = new OpenIdConnectProvider(
            mockResolver.Object,
            CreateStrictMock<IProviderKeySetResolver>().Object,
            CreateStrictMock<IConnectionCredentialProvider>().Object,
            MockLogger.Object
        );
        var connection = CreateConnection();
        var options = CreateOptions();

        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await provider.GetMetadataOrDefaultAsync(connection, options, CancellationToken.None)
        );
    }

    [Fact]
    public async Task GetMetadataOrDefaultAsync_WhenTheProviderRedirects_ReturnsNull()
    {
        ExpectUnreachable("provider_unavailable");
        Handler.Respond = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://other.example.test/");
            return response;
        };
        var provider = CreateProvider();

        var metadata = await provider.GetMetadataOrDefaultAsync(
            CreateConnection(),
            CreateOptions(),
            CancellationToken.None
        );

        Assert.Null(metadata);
    }

    [Fact]
    public async Task GetMetadataOrDefaultAsync_WhenTheFetchFails_ReturnsNull()
    {
        ExpectUnreachable("provider_unavailable");
        Handler.Respond = _ => throw new HttpRequestException("unreachable");
        var provider = CreateProvider();

        var metadata = await provider.GetMetadataOrDefaultAsync(
            CreateConnection(),
            CreateOptions(),
            CancellationToken.None
        );

        Assert.Null(metadata);
    }

    [Fact]
    public async Task GetMetadataOrDefaultAsync_WhenTheDocumentIsPastItsHour_ReturnsNull()
    {
        ExpectUnreachable("provider_unavailable");
        Handler.Respond = _ => Json(HttpStatusCode.OK, CreateDocument());
        var provider = CreateProvider();
        var first = await provider.GetMetadataOrDefaultAsync(
            CreateConnection(),
            CreateOptions(),
            CancellationToken.None
        );
        Assert.NotNull(first);
        Handler.Respond = _ => throw new HttpRequestException("unreachable");
        TimeProvider.Advance(TimeSpan.FromMinutes(61));

        var metadata = await provider.GetMetadataOrDefaultAsync(
            CreateConnection(),
            CreateOptions(),
            CancellationToken.None
        );

        Assert.Null(metadata);
    }

    #endregion

    #region RefreshSigningKeysOrDefaultAsync Tests

    [Fact]
    public async Task RefreshSigningKeysOrDefaultAsync_WhenAKidIsUnknown_FetchesOnceWithinFiveMinutes()
    {
        var keySet = CreateKeySet();
        Handler.Respond = request =>
            request.RequestUri?.AbsolutePath == "/jwks"
                ? Json(HttpStatusCode.OK, keySet)
                : Json(HttpStatusCode.OK, CreateDocument());
        var provider = CreateProvider();
        var connection = CreateConnection();
        var options = CreateOptions();
        Assert.NotNull(
            await provider.GetSigningKeysOrDefaultAsync(connection, options, CancellationToken.None)
        );
        TimeProvider.Advance(TimeSpan.FromMinutes(1));

        var refreshed = await provider.RefreshSigningKeysOrDefaultAsync(
            connection,
            options,
            CancellationToken.None
        );
        await provider.RefreshSigningKeysOrDefaultAsync(
            connection,
            options,
            CancellationToken.None
        );

        Assert.NotNull(refreshed);
        Assert.Equal(1, Handler.Count("/jwks"));
    }

    #endregion

    #region CreateRegistration Tests

    [Fact]
    public void CreateRegistration_WhenCalled_UsesTheUpstreamTransport()
    {
        var provider = CreateProvider();

        var registration = provider.CreateRegistration(CreateOptions(), credentials: []);

        Assert.Equal(Issuer, registration.Authority);
        Assert.Equal(OpenIdClientTransports.Upstream, registration.Transport);
        Assert.NotNull(registration.Credentials);
        Assert.Empty(registration.Credentials);
    }

    #endregion

    private static HttpResponseMessage Json(HttpStatusCode statusCode, string body) =>
        new(statusCode)
        {
            Content = new StringContent(body, SecureEncoding.UTF8, "application/json"),
        };

    private sealed class ProviderHandler : HttpMessageHandler
    {
        private List<string> Paths { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        public int Count(string path) => Paths.Count(x => x == path);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Paths.Add(request.RequestUri?.AbsolutePath ?? string.Empty);
            return Task.FromResult(Respond(request));
        }
    }
}
