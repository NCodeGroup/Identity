// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Moq;
using NCode.Identity.OpenId.Client.ProofOfPossession;
using NCode.Jose.DPoP;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests.ProofOfPossession;

public class DefaultDPoPProofFactoryTests : BaseTests, IAsyncLifetime
{
    private const string Authority = "https://op.example.test";

    private DPoPTestContext DPoPContext { get; } = new();

    private ClientRegistration Registration { get; } =
        new(Authority, "client-1", "none") { DPoPKeyRing = DPoPTestContext.KeyRingName };

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await DPoPContext.DisposeAsync();

    private Mock<IProviderMetadataResolver> CreateMetadataMock()
    {
        var mock = CreateStrictMock<IProviderMetadataResolver>();
        mock.Setup(x =>
                x.GetMetadataAsync(
                    Authority,
                    OpenIdClientTransports.Host,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new OpenIdProviderMetadata { DPoPSigningAlgValuesSupported = ["ES256"] })
            .Verifiable();
        return mock;
    }

    private static HttpResponseMessage CreateResponse(HttpStatusCode statusCode, string nonce)
    {
        var response = new HttpResponseMessage(statusCode);
        response.Headers.TryAddWithoutValidation("DPoP-Nonce", nonce);
        return response;
    }

    private DefaultDPoPProofFactory CreateFactory(Mock<IProviderMetadataResolver> mock) =>
        new(mock.Object, DPoPContext.CreateResolver(DPoPContext.EcKey), DPoPContext.NonceStore);

    private DPoPProof Validate(string proof, string uri)
    {
        var result = DPoPContext.ProofService.ValidateProof(
            proof,
            new DPoPProofValidationParameters
            {
                HttpMethod = "GET",
                HttpUri = uri,
                AllowedAlgorithms = ["ES256"],
                Lifetime = TimeSpan.FromMinutes(1),
                AccessToken = "at",
            }
        );

        Assert.True(result.IsValid, result.FailureReason);
        return Assert.IsType<DPoPProof>(result.Proof);
    }

    #region CreateResourceProofAsync Tests

    [Fact]
    public async Task CreateResourceProofAsync_WithPinnedKey_CreatesProofWithAth()
    {
        var factory = CreateFactory(CreateMetadataMock());
        const string uri = "https://api.example.test/orders";

        var proof = await factory.CreateResourceProofAsync(
            Registration,
            DPoPContext.Thumbprint(DPoPContext.EcKey),
            HttpMethod.Get,
            new Uri(uri),
            "at",
            CancellationToken.None
        );

        var result = Validate(proof, uri);
        Assert.Equal(DPoPContext.Thumbprint(DPoPContext.EcKey), result.JwkThumbprint);
        Assert.True(DPoPTestContext.DecodePayload(proof).TryGetProperty("ath", out _));
    }

    [Fact]
    public async Task CreateResourceProofAsync_AfterRecordNonce_CarriesNonce()
    {
        var factory = CreateFactory(CreateMetadataMock());
        using var answer = CreateResponse(HttpStatusCode.OK, "server-nonce");
        factory.RecordNonce(Registration, new Uri("https://api.example.test/x"), answer);
        const string uri = "https://api.example.test/orders";

        var proof = await factory.CreateResourceProofAsync(
            Registration,
            DPoPContext.Thumbprint(DPoPContext.EcKey),
            HttpMethod.Get,
            new Uri(uri),
            "at",
            CancellationToken.None
        );

        Assert.Equal("server-nonce", Validate(proof, uri).Nonce);
    }

    [Fact]
    public async Task CreateResourceProofAsync_WithUnknownThumbprint_Throws()
    {
        var factory = CreateFactory(CreateMetadataMock());

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await factory.CreateResourceProofAsync(
                Registration,
                "unknown-thumbprint",
                HttpMethod.Get,
                new Uri("https://api.example.test/orders"),
                "at",
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task CreateResourceProofAsync_WithRelativeUri_Throws()
    {
        var factory = CreateFactory(CreateStrictMock<IProviderMetadataResolver>());

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await factory.CreateResourceProofAsync(
                Registration,
                DPoPContext.Thumbprint(DPoPContext.EcKey),
                HttpMethod.Get,
                new Uri("/orders", UriKind.Relative),
                "at",
                CancellationToken.None
            )
        );
    }

    #endregion

    #region RecordNonce Tests

    [Fact]
    public void RecordNonce_WithRelativeUri_Throws()
    {
        var factory = CreateFactory(CreateStrictMock<IProviderMetadataResolver>());
        using var answer = CreateResponse(HttpStatusCode.OK, "server-nonce");

        Assert.Throws<ArgumentException>(() =>
            factory.RecordNonce(Registration, new Uri("/x", UriKind.Relative), answer)
        );
    }

    [Fact]
    public async Task RecordNonce_WithValueThatIsNotANonce_KeepsNone()
    {
        var factory = CreateFactory(CreateMetadataMock());
        using var answer = CreateResponse(HttpStatusCode.OK, "not a nonce");
        factory.RecordNonce(Registration, new Uri("https://api.example.test/x"), answer);
        const string uri = "https://api.example.test/orders";

        var proof = await factory.CreateResourceProofAsync(
            Registration,
            DPoPContext.Thumbprint(DPoPContext.EcKey),
            HttpMethod.Get,
            new Uri(uri),
            "at",
            CancellationToken.None
        );

        Assert.Null(Validate(proof, uri).Nonce);
    }

    #endregion

    #region IsNonceChallenge Tests

    [Fact]
    public void IsNonceChallenge_WithDPoPChallengeAndNonce_ReturnsTrue()
    {
        var factory = CreateFactory(CreateStrictMock<IProviderMetadataResolver>());
        using var answer = CreateResponse(HttpStatusCode.Unauthorized, "server-nonce");
        answer.Headers.TryAddWithoutValidation("WWW-Authenticate", "DPoP error=\"use_dpop_nonce\"");

        Assert.True(factory.IsNonceChallenge(answer));
    }

    [Fact]
    public void IsNonceChallenge_WithBearerChallenge_ReturnsFalse()
    {
        var factory = CreateFactory(CreateStrictMock<IProviderMetadataResolver>());
        using var answer = CreateResponse(HttpStatusCode.Unauthorized, "server-nonce");
        answer.Headers.TryAddWithoutValidation(
            "WWW-Authenticate",
            "Bearer error=\"use_dpop_nonce\""
        );

        Assert.False(factory.IsNonceChallenge(answer));
    }

    #endregion
}
