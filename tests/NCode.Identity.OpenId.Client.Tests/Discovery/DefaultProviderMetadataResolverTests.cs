// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Client.Discovery;
using NCode.Identity.OpenId.Client.Http;
using NCode.Identity.OpenId.Client.Options;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests.Discovery;

public class DefaultProviderMetadataResolverTests : BaseTests
{
    private const string Authority = "https://op.example.test";

    private Mock<IHttpClientFactory> MockHttpClientFactory { get; }

    private FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UnixEpoch);

    public DefaultProviderMetadataResolverTests()
    {
        MockHttpClientFactory = CreateStrictMock<IHttpClientFactory>();
    }

    private DefaultProviderMetadataResolver CreateResolver(
        HttpMessageHandler handler,
        string httpClientName = OpenIdClientDefaults.HttpClientName
    )
    {
        MockHttpClientFactory
            .Setup(x => x.CreateClient(httpClientName))
            .Returns(new HttpClient(handler, disposeHandler: false))
            .Verifiable();

        return CreateResolverCore();
    }

    private DefaultProviderMetadataResolver CreateResolverCore()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new OpenIdClientOptions());
        return new DefaultProviderMetadataResolver(
            CreateLooseMock<ILogger<DefaultProviderMetadataResolver>>().Object,
            TimeProvider,
            options,
            new ProviderHttpClient(MockHttpClientFactory.Object, options)
        );
    }

    private static string CreateDocument(
        string issuer = Authority,
        bool includeJwksUri = true,
        string? revocationEndpoint = null
    ) =>
        $$"""
            {
              "issuer": "{{issuer}}",
              "authorization_endpoint": "{{issuer.TrimEnd('/')}}/authorize",
              "token_endpoint": "{{issuer.TrimEnd('/')}}/token"
              {{(includeJwksUri ? $$""", "jwks_uri": "{{issuer.TrimEnd('/')}}/jwks" """ : "")}}
              {{(
                revocationEndpoint is null
                    ? ""
                    : $$""", "revocation_endpoint": "{{revocationEndpoint}}" """
            )}}
            }
            """;

    private static string CreateDocumentWithMtlsAlias(string tokenEndpointAlias) =>
        $$"""
            {
              "issuer": "{{Authority}}",
              "token_endpoint": "{{Authority}}/token",
              "jwks_uri": "{{Authority}}/jwks",
              "mtls_endpoint_aliases": { "token_endpoint": "{{tokenEndpointAlias}}" }
            }
            """;

    #region GetMetadataAsync Tests

    [Fact]
    public async Task GetMetadataAsync_WithValidDocument_ReturnsMetadata()
    {
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, CreateDocument());
        var resolver = CreateResolver(handler);

        var metadata = await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Host,
            CancellationToken.None
        );

        Assert.Equal(Authority, metadata.Issuer);
        Assert.Equal($"{Authority}/token", metadata.TokenEndpoint);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "https://op.example.test/.well-known/openid-configuration",
            request.RequestUri?.AbsoluteUri
        );
        Assert.Equal("application/json", request.Accept);
    }

    [Fact]
    public async Task GetMetadataAsync_WithPathAuthority_FetchesUnderPath()
    {
        const string pathAuthority = "https://op.example.test/t1/";
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocument(pathAuthority)
        );
        var resolver = CreateResolver(handler);

        var metadata = await resolver.GetMetadataAsync(
            pathAuthority,
            OpenIdClientTransports.Host,
            CancellationToken.None
        );

        Assert.Equal(pathAuthority, metadata.Issuer);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(
            "https://op.example.test/t1/.well-known/openid-configuration",
            request.RequestUri?.AbsoluteUri
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WithIssuerMismatch_Throws()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocument("https://op.example.test/")
        );
        var resolver = CreateResolver(handler);

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WithMissingJwksUri_Throws()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocument(includeJwksUri: false)
        );
        var resolver = CreateResolver(handler);

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WithInsecureEndpoint_Throws()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocument(revocationEndpoint: "http://evil.test/r")
        );
        var resolver = CreateResolver(handler);

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WithMtlsEndpointAliases_ReturnsAliases()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocumentWithMtlsAlias("https://mtls.op.example.test/token")
        );
        var resolver = CreateResolver(handler);

        var metadata = await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Host,
            CancellationToken.None
        );

        Assert.NotNull(metadata.MtlsEndpointAliases);
        Assert.Equal(
            "https://mtls.op.example.test/token",
            metadata.MtlsEndpointAliases["token_endpoint"]
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WithInsecureMtlsEndpointAlias_Throws()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocumentWithMtlsAlias("http://mtls.op.example.test/token")
        );
        var resolver = CreateResolver(handler);

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WhenAnEndpointIsHttpOffLoopback_ThrowsOfferingLoopback()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocument(revocationEndpoint: "http://evil.test/r")
        );
        var resolver = CreateResolver(handler);

        var exception = await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );

        Assert.Equal(
            "The revocation_endpoint of the discovery document is not an https URL (or http on a loopback host).",
            exception.Message
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WithServerError_Throws()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.InternalServerError,
            """{"error":"boom"}"""
        );
        var resolver = CreateResolver(handler);

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WhenTheProviderIsUnreachable_Throws()
    {
        var handler = new StubHttpMessageHandler(
            (_, _) => throw new HttpRequestException("unreachable")
        );
        var resolver = CreateResolver(handler);

        var exception = await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );

        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Theory]
    [InlineData("[]", "application/json")]
    [InlineData("null", "application/json")]
    [InlineData("<html></html>", "text/html")]
    public async Task GetMetadataAsync_WithNonObjectResponse_Throws(string body, string mediaType)
    {
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, body, mediaType);
        var resolver = CreateResolver(handler);

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WithUndeserializableDocument_ThrowsWithJsonException()
    {
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, """{"issuer":123}""");
        var resolver = CreateResolver(handler);

        var exception = await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );

        Assert.IsAssignableFrom<JsonException>(exception.InnerException);
    }

    [Fact]
    public async Task GetMetadataAsync_WithSecondCallWithinInterval_UsesCache()
    {
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, CreateDocument());
        var resolver = CreateResolver(handler);

        var first = await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Host,
            CancellationToken.None
        );
        var second = await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Host,
            CancellationToken.None
        );

        Assert.Same(first, second);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetMetadataAsync_WithInsecureAuthority_ThrowsArgumentException()
    {
        var resolver = CreateResolverCore();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await resolver.GetMetadataAsync(
                "http://op.example.test",
                OpenIdClientTransports.Host,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WhenTheTransportsDiffer_FetchesEachOnce()
    {
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.OK, CreateDocument());
        var resolver = CreateResolver(handler);
        MockHttpClientFactory
            .Setup(x => x.CreateClient(OpenIdClientDefaults.UpstreamHttpClientName))
            .Returns(new HttpClient(handler, disposeHandler: false))
            .Verifiable();

        await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Host,
            CancellationToken.None
        );
        await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Upstream,
            CancellationToken.None
        );
        await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Host,
            CancellationToken.None
        );
        await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Upstream,
            CancellationToken.None
        );

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task GetMetadataAsync_WhenUpstreamAndTheAuthorityIsHttp_Throws()
    {
        var resolver = CreateResolverCore();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await resolver.GetMetadataAsync(
                "http://localhost",
                OpenIdClientTransports.Upstream,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WhenUpstreamAndAnEndpointIsLoopbackHttp_ThrowsRequiringHttps()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocument(revocationEndpoint: "http://localhost/r")
        );
        var resolver = CreateResolver(handler, OpenIdClientDefaults.UpstreamHttpClientName);

        var exception = await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Upstream,
                CancellationToken.None
            )
        );

        Assert.Equal(
            "The revocation_endpoint of the discovery document is not an https URL.",
            exception.Message
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WhenUpstreamAndAnMtlsAliasIsLoopbackHttp_ThrowsRequiringHttps()
    {
        var handler = StubHttpMessageHandler.Respond(
            HttpStatusCode.OK,
            CreateDocumentWithMtlsAlias("http://localhost/token")
        );
        var resolver = CreateResolver(handler, OpenIdClientDefaults.UpstreamHttpClientName);

        var exception = await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Upstream,
                CancellationToken.None
            )
        );

        Assert.Equal(
            "The mtls_endpoint_aliases entry 'token_endpoint' of the discovery document is not an https URL.",
            exception.Message
        );
    }

    [Fact]
    public async Task GetMetadataAsync_WhenUpstreamFetchFailed_RemembersTheFailureForAMinute()
    {
        var handler = StubHttpMessageHandler.Respond(HttpStatusCode.ServiceUnavailable, "{}");
        var resolver = CreateResolver(handler, OpenIdClientDefaults.UpstreamHttpClientName);

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Upstream,
                CancellationToken.None
            )
        );
        TimeProvider.Advance(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Upstream,
                CancellationToken.None
            )
        );
        Assert.Single(handler.Requests);

        TimeProvider.Advance(TimeSpan.FromSeconds(31));
        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Upstream,
                CancellationToken.None
            )
        );

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task GetMetadataAsync_WhenUpstreamDocumentIsOlderThanAnHourAndRefreshFails_Throws()
    {
        var handler = StubHttpMessageHandler.Sequence(
            StubHttpMessageHandler.CreateResponse(HttpStatusCode.OK, CreateDocument()),
            StubHttpMessageHandler.CreateResponse(HttpStatusCode.ServiceUnavailable, "{}"),
            StubHttpMessageHandler.CreateResponse(HttpStatusCode.ServiceUnavailable, "{}")
        );
        var resolver = CreateResolver(handler, OpenIdClientDefaults.UpstreamHttpClientName);
        var first = await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Upstream,
            CancellationToken.None
        );

        TimeProvider.Advance(TimeSpan.FromMinutes(16));
        var stale = await resolver.GetMetadataAsync(
            Authority,
            OpenIdClientTransports.Upstream,
            CancellationToken.None
        );
        TimeProvider.Advance(TimeSpan.FromMinutes(45));

        Assert.Same(first, stale);
        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await resolver.GetMetadataAsync(
                Authority,
                OpenIdClientTransports.Upstream,
                CancellationToken.None
            )
        );
    }

    #endregion
}
