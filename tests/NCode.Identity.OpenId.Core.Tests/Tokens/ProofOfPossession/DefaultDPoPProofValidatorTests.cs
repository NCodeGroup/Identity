// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Moq;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Tokens.ProofOfPossession;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Jose.DPoP;
using NCode.Jwk;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Tokens.ProofOfPossession;

public class DefaultDPoPProofValidatorTests : BaseTests
{
    private const string HttpMethod = "POST";
    private const string HttpUri = "https://op.test/token";
    private const string ProofJwt = "header.payload.signature";
    private const string Thumbprint = "thumbprint";
    private const string Jti = "jti-1";
    private const string TenantId = "tenant-a";
    private const string ServerNonce = "server-nonce";

    private static DateTimeOffset IssuedAt { get; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static TimeSpan Lifetime { get; } = TimeSpan.FromSeconds(60);

    private Mock<IDPoPRequestValidator> MockRequestValidator { get; }
    private Mock<IReadOnlySettingCollection> MockSettings { get; }
    private Mock<OpenIdContext> MockContext { get; }
    private Mock<OpenIdClient> MockClient { get; }
    private Mock<OpenIdTenant> MockTenant { get; }
    private Mock<IOpenIdErrorFactory> MockErrorFactory { get; }
    private DefaultHttpContext HttpContext { get; }

    private DefaultDPoPProofValidator Validator { get; }

    public DefaultDPoPProofValidatorTests()
    {
        MockRequestValidator = CreateStrictMock<IDPoPRequestValidator>();
        MockSettings = CreateLooseMock<IReadOnlySettingCollection>();
        MockContext = CreateStrictMock<OpenIdContext>();
        MockClient = CreateStrictMock<OpenIdClient>();
        MockTenant = CreateStrictMock<OpenIdTenant>();
        MockErrorFactory = CreateLooseMock<IOpenIdErrorFactory>();
        HttpContext = new DefaultHttpContext();

        var mockError = CreateLooseMock<IOpenIdError>();
        MockErrorFactory.Setup(x => x.Create(It.IsAny<string>())).Returns(mockError.Object);
        MockContext.SetupGet(x => x.ErrorFactory).Returns(MockErrorFactory.Object).Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        MockClient.SetupGet(x => x.Settings).Returns(MockSettings.Object).Verifiable();

        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.DPoPSigningAlgValuesSupported))
            .Returns(["ES256"]);
        MockSettings.Setup(x => x.GetValue(OpenIdSettingKeys.DPoPProofLifetime)).Returns(Lifetime);
        MockSettings.Setup(x => x.GetValue(OpenIdSettingKeys.DPoPNonceRequired)).Returns(false);

        Validator = new DefaultDPoPProofValidator(MockRequestValidator.Object);
    }

    #region Scaffolding

    private static DPoPProof CreateProof() =>
        new()
        {
            Algorithm = "ES256",
            PublicKey = new JsonWebKey(
                JsonElement.Parse("""{"kty":"EC","crv":"P-256","x":"x","y":"y"}""")
            ),
            JwkThumbprint = Thumbprint,
            Jti = Jti,
            IssuedAt = IssuedAt,
        };

    private void SetupRequestValidator(
        DPoPRequestValidationResult result,
        bool requireNonce = false
    ) =>
        MockRequestValidator
            .Setup(x =>
                x.ValidateAsync(
                    ProofJwt,
                    It.Is<DPoPRequestValidationParameters>(p =>
                        p.Partition == TenantId
                        && p.RequireNonce == requireNonce
                        && p.ExpectedJwkThumbprint == "expected-jkt"
                        && p.Proof.HttpMethod == HttpMethod
                        && p.Proof.HttpUri == HttpUri
                        && p.Proof.AccessToken == "access-token"
                        && p.Proof.Lifetime == Lifetime
                        && p.Proof.AllowedAlgorithms.SequenceEqual(new[] { "ES256" })
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();

    // Only a result that carries a nonce writes the response's nonce header.
    private void SetupHttp() => MockContext.SetupGet(x => x.Http).Returns(HttpContext).Verifiable();

    private ValueTask<string> InvokeValidateAsync(CancellationToken cancellationToken) =>
        Validator.ValidateAsync(
            MockContext.Object,
            new DPoPProofValidationRequest
            {
                ProofJwt = ProofJwt,
                HttpMethod = HttpMethod,
                HttpUri = HttpUri,
                AccessToken = "access-token",
                ExpectedJwkThumbprint = "expected-jkt",
                Settings = MockClient.Object.Settings,
            },
            cancellationToken
        );

    #endregion

    #region ValidateAsync Tests

    [Fact]
    public async Task ValidateAsync_WhenProofValid_ReturnsThumbprintInTenantPartition()
    {
        var result = DPoPRequestValidationResult.Success(CreateProof(), null);
        SetupRequestValidator(result);

        var thumbprint = await InvokeValidateAsync(CancellationToken.None);

        Assert.Equal(Thumbprint, thumbprint);
        Assert.False(HttpContext.Response.Headers.ContainsKey(OpenIdProtocol.DPoP.NonceHeaderName));
    }

    [Fact]
    public async Task ValidateAsync_WhenSuccessCarriesNonce_SendsItInTheNonceHeader()
    {
        MockSettings.Setup(x => x.GetValue(OpenIdSettingKeys.DPoPNonceRequired)).Returns(true);
        var result = DPoPRequestValidationResult.Success(CreateProof(), ServerNonce);
        SetupRequestValidator(result, requireNonce: true);
        SetupHttp();

        var thumbprint = await InvokeValidateAsync(CancellationToken.None);

        Assert.Equal(Thumbprint, thumbprint);
        Assert.Equal(
            ServerNonce,
            HttpContext.Response.Headers[OpenIdProtocol.DPoP.NonceHeaderName].ToString()
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenProofRejected_ThrowsInvalidDPoPProof()
    {
        var result = DPoPRequestValidationResult.Fail(
            DPoPValidationFailureCodes.InvalidProof,
            "The DPoP proof signature is invalid.",
            null
        );
        SetupRequestValidator(result);

        await Assert.ThrowsAsync<OpenIdException>(() =>
            InvokeValidateAsync(CancellationToken.None).AsTask()
        );

        MockErrorFactory.Verify(
            x => x.Create(OpenIdProtocol.ErrorCodes.InvalidDPoPProof),
            Times.Once
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenProofReplayed_ThrowsInvalidDPoPProof()
    {
        var result = DPoPRequestValidationResult.Fail(
            DPoPValidationFailureCodes.ProofReplayed,
            "The DPoP proof has already been used.",
            null
        );
        SetupRequestValidator(result);

        await Assert.ThrowsAsync<OpenIdException>(() =>
            InvokeValidateAsync(CancellationToken.None).AsTask()
        );

        MockErrorFactory.Verify(
            x => x.Create(OpenIdProtocol.ErrorCodes.InvalidDPoPProof),
            Times.Once
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenNonceChallenged_SendsNonceHeaderAndThrowsUseDPoPNonce()
    {
        MockSettings.Setup(x => x.GetValue(OpenIdSettingKeys.DPoPNonceRequired)).Returns(true);
        var result = DPoPRequestValidationResult.Fail(
            DPoPValidationFailureCodes.UseNonce,
            "The DPoP proof requires a server-provided nonce.",
            ServerNonce
        );
        SetupRequestValidator(result, requireNonce: true);
        SetupHttp();

        await Assert.ThrowsAsync<OpenIdException>(() =>
            InvokeValidateAsync(CancellationToken.None).AsTask()
        );

        Assert.Equal(
            ServerNonce,
            HttpContext.Response.Headers[OpenIdProtocol.DPoP.NonceHeaderName].ToString()
        );
        MockErrorFactory.Verify(x => x.Create(OpenIdProtocol.ErrorCodes.UseDPoPNonce), Times.Once);
    }

    #endregion
}
