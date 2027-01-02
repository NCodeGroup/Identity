// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Moq;
using NCode.Identity.OpenId.Client.Http;
using NCode.Identity.OpenId.Client.MutualTls;
using NCode.Identity.OpenId.Client.Options;
using NCode.Identity.OpenId.Client.Tests.ProofOfPossession;
using NCode.Identity.OpenId.Client.Tokens;
using NCode.Jose.DPoP.Http.Nonces;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests.Tokens;

public class ClientRequestSenderTests : BaseTests, IAsyncLifetime
{
    private static ProviderEndpoint Endpoint { get; } =
        new(OpenIdProtocol.MetadataNames.TokenEndpoint, "https://op.example.test/token");

    private DPoPTestContext DPoPContext { get; } = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await DPoPContext.DisposeAsync();

    private Mock<IHttpClientFactory> MockHttpClientFactory { get; }

    public ClientRequestSenderTests()
    {
        MockHttpClientFactory = CreateStrictMock<IHttpClientFactory>();
    }

    private Mock<IClientAuthenticator> CreateAuthenticatorMock()
    {
        var mock = CreateStrictMock<IClientAuthenticator>();
        mock.Setup(x => x.MethodName).Returns("test").Verifiable();
        return mock;
    }

    private ClientRequestSender CreateSender(params IClientAuthenticator[] authenticators) =>
        new(
            new ProviderHttpClient(
                MockHttpClientFactory.Object,
                Microsoft.Extensions.Options.Options.Create(new OpenIdClientOptions())
            ),
            authenticators,
            new ClientCertificateProvider(
                CreateStrictMock<IClientKeyRingProvider>().Object,
                TimeProvider.System
            )
        );

    private void SetupHttpClient(
        HttpMessageHandler handler,
        string name = OpenIdClientDefaults.HttpClientName
    ) =>
        MockHttpClientFactory
            .Setup(x => x.CreateClient(name))
            .Returns(new HttpClient(handler, disposeHandler: false))
            .Verifiable();

    private static ClientRegistration CreateRegistration(string method = "test") =>
        new("https://op.example.test", "client-1", method);

    #region PostFormAsync Tests

    [Fact]
    public async Task PostFormAsync_WithKnownMethod_PostsAuthenticatedForm()
    {
        var mockAuthenticator = CreateAuthenticatorMock();
        mockAuthenticator.Setup(x => x.UsesMutualTls).Returns(false).Verifiable();
        mockAuthenticator
            .Setup(x =>
                x.AuthenticateAsync(It.IsAny<ClientAuthenticationContext>(), CancellationToken.None)
            )
            .Callback<ClientAuthenticationContext, CancellationToken>(
                (context, _) =>
                    context.Parameters.Add(new KeyValuePair<string, string>("auth", "1"))
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        var response = await sender.PostFormAsync(
            CreateRegistration(),
            new OpenIdProviderMetadata(),
            Endpoint,
            [new KeyValuePair<string, string>("a", "b")],
            CancellationToken.None
        );

        Assert.Equal(200, response.StatusCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Endpoint.Url, request.RequestUri?.AbsoluteUri);
        Assert.Equal("application/json", request.Accept);
        Assert.Equal("a=b&auth=1", request.Body);
    }

    [Fact]
    public async Task PostFormAsync_WhenIncludeClientIdAndAuthenticatorAddsNone_AppendsClientId()
    {
        var mockAuthenticator = CreateAuthenticatorMock();
        mockAuthenticator.Setup(x => x.UsesMutualTls).Returns(false).Verifiable();
        mockAuthenticator
            .Setup(x =>
                x.AuthenticateAsync(It.IsAny<ClientAuthenticationContext>(), CancellationToken.None)
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        await sender.PostFormAsync(
            CreateRegistration(),
            new OpenIdProviderMetadata(),
            Endpoint,
            [new KeyValuePair<string, string>("a", "b")],
            includeClientId: true,
            CancellationToken.None
        );

        var request = Assert.Single(handler.Requests);
        Assert.Equal("a=b&client_id=client-1", request.Body);
    }

    [Fact]
    public async Task PostFormAsync_WhenIncludeClientIdAndAuthenticatorAddsClientId_SendsItOnce()
    {
        var mockAuthenticator = CreateAuthenticatorMock();
        mockAuthenticator.Setup(x => x.UsesMutualTls).Returns(false).Verifiable();
        mockAuthenticator
            .Setup(x =>
                x.AuthenticateAsync(It.IsAny<ClientAuthenticationContext>(), CancellationToken.None)
            )
            .Callback<ClientAuthenticationContext, CancellationToken>(
                (context, _) =>
                    context.Parameters.Add(
                        new KeyValuePair<string, string>("client_id", "client-1")
                    )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        await sender.PostFormAsync(
            CreateRegistration(),
            new OpenIdProviderMetadata(),
            Endpoint,
            [new KeyValuePair<string, string>("a", "b")],
            includeClientId: true,
            CancellationToken.None
        );

        var request = Assert.Single(handler.Requests);
        Assert.Equal("a=b&client_id=client-1", request.Body);
    }

    [Fact]
    public async Task PostFormAsync_WhenNotIncludeClientId_SendsNoClientId()
    {
        var mockAuthenticator = CreateAuthenticatorMock();
        mockAuthenticator.Setup(x => x.UsesMutualTls).Returns(false).Verifiable();
        mockAuthenticator
            .Setup(x =>
                x.AuthenticateAsync(It.IsAny<ClientAuthenticationContext>(), CancellationToken.None)
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        await sender.PostFormAsync(
            CreateRegistration(),
            new OpenIdProviderMetadata(),
            Endpoint,
            [new KeyValuePair<string, string>("a", "b")],
            includeClientId: false,
            CancellationToken.None
        );

        var request = Assert.Single(handler.Requests);
        Assert.Equal("a=b", request.Body);
    }

    private Mock<IClientAuthenticator> CreateFormAuthenticatorMock()
    {
        var mock = CreateAuthenticatorMock();
        mock.Setup(x => x.UsesMutualTls).Returns(false).Verifiable();
        mock.Setup(x =>
                x.AuthenticateAsync(It.IsAny<ClientAuthenticationContext>(), CancellationToken.None)
            )
            .Callback<ClientAuthenticationContext, CancellationToken>(
                (context, _) =>
                    context.Parameters.Add(new KeyValuePair<string, string>("auth", "1"))
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        return mock;
    }

    private ValueTask<ProviderHttpResponse> PostWithDPoPAsync(
        ClientRequestSender sender,
        bool withKey,
        CancellationToken cancellationToken
    ) =>
        sender.PostFormAsync(
            CreateRegistration(),
            new OpenIdProviderMetadata(),
            Endpoint,
            [new KeyValuePair<string, string>("a", "b")],
            includeClientId: false,
            withKey ? DPoPContext.CreateProofKey(DPoPContext.EcKey) : null,
            cancellationToken
        );

    [Fact]
    public async Task PostFormAsync_WithDPoPKey_SendsProofHeader()
    {
        var mockAuthenticator = CreateFormAuthenticatorMock();
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        await PostWithDPoPAsync(sender, withKey: true, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.NotNull(request.DPoP);
        var payload = DPoPTestContext.DecodePayload(request.DPoP);
        Assert.Equal("POST", payload.GetProperty("htm").GetString());
        Assert.Equal(Endpoint.Url, payload.GetProperty("htu").GetString());
        Assert.False(payload.TryGetProperty("nonce", out _));
    }

    [Fact]
    public async Task PostFormAsync_WithoutDPoPKey_SendsNoProofHeader()
    {
        var mockAuthenticator = CreateFormAuthenticatorMock();
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        await PostWithDPoPAsync(sender, withKey: false, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Null(request.DPoP);
    }

    [Fact]
    public async Task PostFormAsync_WhenUseDPoPNonce_RetriesOnceWithNonce()
    {
        var mockAuthenticator = CreateFormAuthenticatorMock();
        var handler = StubHttpMessageHandler.Sequence(
            StubHttpMessageHandler.CreateResponse(
                HttpStatusCode.BadRequest,
                """{"error":"use_dpop_nonce"}""",
                "n-1"
            ),
            StubHttpMessageHandler.CreateResponse(HttpStatusCode.OK, "{}")
        );
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        var response = await PostWithDPoPAsync(sender, withKey: true, CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
        var proof = handler.Requests[1].DPoP;
        Assert.NotNull(proof);
        var payload = DPoPTestContext.DecodePayload(proof);
        Assert.Equal("n-1", payload.GetProperty("nonce").GetString());
        Assert.Equal("a=b&auth=1", handler.Requests[0].Body);
        Assert.Equal("a=b&auth=1", handler.Requests[1].Body);
        mockAuthenticator.Verify(
            x =>
                x.AuthenticateAsync(
                    It.IsAny<ClientAuthenticationContext>(),
                    CancellationToken.None
                ),
            Times.Exactly(2)
        );
    }

    [Fact]
    public async Task PostFormAsync_WhenUseDPoPNonceTwice_ReturnsSecondError()
    {
        var mockAuthenticator = CreateFormAuthenticatorMock();
        var handler = StubHttpMessageHandler.Sequence(
            StubHttpMessageHandler.CreateResponse(
                HttpStatusCode.BadRequest,
                """{"error":"use_dpop_nonce"}""",
                "n-1"
            ),
            StubHttpMessageHandler.CreateResponse(
                HttpStatusCode.BadRequest,
                """{"error":"use_dpop_nonce"}""",
                "n-2"
            )
        );
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        var response = await PostWithDPoPAsync(sender, withKey: true, CancellationToken.None);

        Assert.Equal(400, response.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task PostFormAsync_WhenUseDPoPNonceWithoutNonceHeader_DoesNotRetry()
    {
        var mockAuthenticator = CreateFormAuthenticatorMock();
        var handler = StubHttpMessageHandler.Sequence(
            StubHttpMessageHandler.CreateResponse(
                HttpStatusCode.BadRequest,
                """{"error":"use_dpop_nonce"}"""
            )
        );
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        var response = await PostWithDPoPAsync(sender, withKey: true, CancellationToken.None);

        Assert.Equal(400, response.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task PostFormAsync_WhenSuccessCarriesNonce_RecordsIt()
    {
        var mockAuthenticator = CreateFormAuthenticatorMock();
        var handler = StubHttpMessageHandler.Sequence(
            StubHttpMessageHandler.CreateResponse(HttpStatusCode.OK, "{}", "n-2")
        );
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        await PostWithDPoPAsync(sender, withKey: true, CancellationToken.None);

        var nonceKey = DPoPNonceKey.Create(DPoPTestContext.ClientId, new Uri(Endpoint.Url));
        Assert.Equal("n-2", DPoPContext.NonceStore.GetNonce(nonceKey));
    }

    [Fact]
    public async Task PostFormAsync_WithUnknownMethod_Throws()
    {
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        var sender = CreateSender(CreateAuthenticatorMock().Object);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await sender.PostFormAsync(
                CreateRegistration("other"),
                new OpenIdProviderMetadata(),
                Endpoint,
                [],
                CancellationToken.None
            )
        );

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task PostFormAsync_WithInsecureEndpoint_Throws()
    {
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        var sender = CreateSender(CreateAuthenticatorMock().Object);

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await sender.PostFormAsync(
                CreateRegistration(),
                new OpenIdProviderMetadata(),
                new ProviderEndpoint(
                    OpenIdProtocol.MetadataNames.TokenEndpoint,
                    "http://op.example.test/token"
                ),
                [],
                CancellationToken.None
            )
        );

        Assert.Empty(handler.Requests);
    }

    private const string Alias = "https://mtls.op.example.test/token";

    private static OpenIdProviderMetadata CreateMetadataWithAlias() =>
        new()
        {
            MtlsEndpointAliases = new Dictionary<string, string>
            {
                [OpenIdProtocol.MetadataNames.TokenEndpoint] = Alias,
            },
        };

    private Mock<IClientAuthenticator> CreateMutualTlsAuthenticatorMock()
    {
        var mock = CreateAuthenticatorMock();
        mock.Setup(x => x.UsesMutualTls).Returns(true).Verifiable();
        mock.Setup(x =>
                x.AuthenticateAsync(It.IsAny<ClientAuthenticationContext>(), CancellationToken.None)
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        return mock;
    }

    private (ClientRequestSender Sender, ClientRegistration Registration) CreateMutualTlsSender(
        Mock<IClientAuthenticator> mockAuthenticator
    )
    {
        var registration = CreateRegistration();
        var mockProvider = CreateStrictMock<ClientCertificateProvider>(
            CreateStrictMock<IClientKeyRingProvider>().Object,
            TimeProvider.System
        );
        mockProvider
            .Setup(x => x.SelectHttpClientName(registration))
            .Returns("mtls-client")
            .Verifiable();
        var sender = new ClientRequestSender(
            new ProviderHttpClient(
                MockHttpClientFactory.Object,
                Microsoft.Extensions.Options.Options.Create(new OpenIdClientOptions())
            ),
            [mockAuthenticator.Object],
            mockProvider.Object
        );
        return (sender, registration);
    }

    [Fact]
    public async Task PostFormAsync_WithMutualTlsAndAlias_PostsToAliasThroughCertificateClient()
    {
        var (sender, registration) = CreateMutualTlsSender(CreateMutualTlsAuthenticatorMock());
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler, "mtls-client");

        await sender.PostFormAsync(
            registration,
            CreateMetadataWithAlias(),
            Endpoint,
            [],
            CancellationToken.None
        );

        var request = Assert.Single(handler.Requests);
        Assert.Equal(Alias, request.RequestUri?.AbsoluteUri);
    }

    [Fact]
    public async Task PostFormAsync_WithMutualTlsWithoutAlias_PostsToEndpointThroughCertificateClient()
    {
        var (sender, registration) = CreateMutualTlsSender(CreateMutualTlsAuthenticatorMock());
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler, "mtls-client");

        await sender.PostFormAsync(
            registration,
            new OpenIdProviderMetadata(),
            Endpoint,
            [],
            CancellationToken.None
        );

        var request = Assert.Single(handler.Requests);
        Assert.Equal(Endpoint.Url, request.RequestUri?.AbsoluteUri);
    }

    [Fact]
    public async Task PostFormAsync_WithMutualTlsAndDPoP_ProvesTheAlias()
    {
        var (sender, registration) = CreateMutualTlsSender(CreateMutualTlsAuthenticatorMock());
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler, "mtls-client");

        await sender.PostFormAsync(
            registration,
            CreateMetadataWithAlias(),
            Endpoint,
            [],
            includeClientId: false,
            DPoPContext.CreateProofKey(DPoPContext.EcKey),
            CancellationToken.None
        );

        var request = Assert.Single(handler.Requests);
        Assert.NotNull(request.DPoP);
        var payload = DPoPTestContext.DecodePayload(request.DPoP);
        Assert.Equal(Alias, payload.GetProperty("htu").GetString());
    }

    [Fact]
    public async Task PostFormAsync_WithoutMutualTls_IgnoresAlias()
    {
        var mockAuthenticator = CreateFormAuthenticatorMock();
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, "{}");
        SetupHttpClient(handler);
        var sender = CreateSender(mockAuthenticator.Object);

        await sender.PostFormAsync(
            CreateRegistration(),
            CreateMetadataWithAlias(),
            Endpoint,
            [],
            CancellationToken.None
        );

        var request = Assert.Single(handler.Requests);
        Assert.Equal(Endpoint.Url, request.RequestUri?.AbsoluteUri);
    }

    [Fact]
    public async Task PostFormAsync_WhenAnUpstreamRegistrationUsesMutualTls_Throws()
    {
        var mockAuthenticator = CreateAuthenticatorMock();
        mockAuthenticator.Setup(x => x.UsesMutualTls).Returns(true).Verifiable();
        var sender = CreateSender(mockAuthenticator.Object);
        var registration = new ClientRegistration("https://op.example.test", "client-1", "test")
        {
            Transport = OpenIdClientTransports.Upstream,
        };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await sender.PostFormAsync(
                registration,
                new OpenIdProviderMetadata(),
                Endpoint,
                [],
                CancellationToken.None
            )
        );

        Assert.Contains("mutual TLS", exception.Message);
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_WithDuplicateMethodNames_Throws()
    {
        var first = CreateAuthenticatorMock();
        var second = CreateAuthenticatorMock();

        Assert.Throws<InvalidOperationException>(() => CreateSender(first.Object, second.Object));
    }

    #endregion

    #region TryRead Tests

    [Fact]
    public void TryRead_WithErrorObject_ReturnsError()
    {
        var response = new ProviderHttpResponse(
            400,
            JsonElement.Parse("""{"error":"invalid_grant","error_description":"d"}""")
        );

        var result = ProtocolErrorReader.TryRead(response, out var error);

        Assert.True(result);
        Assert.NotNull(error);
        Assert.Equal("invalid_grant", error.Error);
        Assert.Equal("d", error.ErrorDescription);
        Assert.Null(error.ErrorUri);
        Assert.Equal(400, error.StatusCode);
    }

    [Fact]
    public void TryRead_WithEmptyObject_ReturnsFalse()
    {
        var response = new ProviderHttpResponse(400, JsonElement.Parse("{}"));

        var result = ProtocolErrorReader.TryRead(response, out var error);

        Assert.False(result);
        Assert.Null(error);
    }

    [Fact]
    public void TryRead_WithNullJson_ReturnsFalse()
    {
        var response = new ProviderHttpResponse(400, null);

        var result = ProtocolErrorReader.TryRead(response, out var error);

        Assert.False(result);
        Assert.Null(error);
    }

    #endregion
}
