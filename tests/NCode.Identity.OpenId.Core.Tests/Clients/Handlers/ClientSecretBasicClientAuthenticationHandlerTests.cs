// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Clients.Handlers;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Secrets.Verifiers;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Clients.Handlers;

public class ClientSecretBasicClientAuthenticationHandlerTests : ClientAuthenticationHandlerTestBase
{
    protected override string AuthenticationMethod =>
        OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic;

    #region Scaffolding

    // A verifier that confirms one secret, as a stored one-way verifier does.
    private sealed class FakeSecretVerifier(string keyId, string secret) : SecretVerifier
    {
        private byte[] Secret { get; } = SecureEncoding.UTF8.GetBytes(secret);

        public override KeyMetadata Metadata { get; } = new() { KeyId = keyId };

        public override string Scheme => SecretVerifierSchemes.Sha256;

        public override bool HasWorkFactor => false;

        public override ValueTask<SecretVerificationResult> VerifyAsync(
            ReadOnlyMemory<byte> secret,
            CancellationToken cancellationToken
        ) =>
            ValueTask.FromResult(
                secret.Span.SequenceEqual(Secret)
                    ? SecretVerificationResult.Success
                    : SecretVerificationResult.Failed
            );
    }

    private ClientSecretBasicClientAuthenticationHandler CreateHandler() =>
        new(
            MockClientResolver.Object,
            MockClientFactory.Object,
            MockAuditEventRecorder.Object,
            MockAttemptLimiter.Object,
            CreateLogger<ClientSecretBasicClientAuthenticationHandler>()
        );

    private void SetupBasicCredentials(string credentials, string scheme = "Basic")
    {
        var encoded = BinaryTextEncoding.EncodeToString(
            SecureEncoding.UTF8.GetBytes(credentials),
            BinaryTextFormat.Base64
        );
        HttpContext.Request.Method = HttpMethods.Post;
        HttpContext.Request.Headers.Authorization = $"{scheme} {encoded}";
    }

    // A client registered for client_secret_basic whose one verifier confirms presented-secret, and the confidential
    // client the factory creates once it does.
    private OpenIdConfidentialClient SetupAuthenticatedClient()
    {
        var client = CreateClient(
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic,
            [OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic],
            readsClientId: false
        );
        IReadOnlyCollection<SecretVerifier> verifiers =
        [
            new FakeSecretVerifier("verifier-1", "presented-secret"),
        ];
        Mock.Get(client).SetupGet(x => x.SecretVerifiers).Returns(verifiers).Verifiable();
        SetupAttemptAdmitted();
        SetupResolvedClient(client);

        var mockConfidentialClient = CreateStrictMock<OpenIdConfidentialClient>();
        mockConfidentialClient.SetupGet(x => x.IsConfidential).Returns(true).Verifiable();
        mockConfidentialClient
            .SetupGet(x => x.ConfidentialClient)
            .Returns(mockConfidentialClient.Object)
            .Verifiable();
        var confidentialClient = mockConfidentialClient.Object;
        MockClientFactory
            .Setup(x =>
                x.CreateConfidentialClientAsync(
                    MockContext.Object,
                    client,
                    OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic,
                    "verifier-1",
                    null,
                    CancellationToken.None
                )
            )
            .ReturnsAsync(confidentialClient)
            .Verifiable();
        return confidentialClient;
    }

    // The 401 challenge names the tenant's issuer as its realm.
    private void SetupChallengeRealm()
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.SetupGet(x => x.Issuer).Returns("https://issuer.example").Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
    }

    #endregion

    #region AuthenticateClientAsync Tests

    [Fact]
    public async Task AuthenticateClientAsync_WhenThereIsNoAuthorizationHeader_ReturnsUndefined()
    {
        HttpContext.Request.Method = HttpMethods.Post;
        var handler = CreateHandler();

        var result = await handler.AuthenticateClientAsync(
            MockContext.Object,
            CancellationToken.None
        );

        Assert.True(result.IsUndefined);
    }

    [Theory]
    [InlineData("Basic")]
    [InlineData("basic")]
    [InlineData("BASIC")]
    public async Task AuthenticateClientAsync_WhenTheSchemeIsInAnyCase_AuthenticatesTheClient(
        string scheme
    )
    {
        // The scheme name matches without regard to case (RFC 9110 §11.1).
        SetupBasicCredentials($"{ClientId}:presented-secret", scheme);
        var expected = SetupAuthenticatedClient();
        var handler = CreateHandler();

        var result = await handler.AuthenticateClientAsync(
            MockContext.Object,
            CancellationToken.None
        );

        Assert.True(result.IsConfidential);
        Assert.Same(expected, result.ConfidentialClient);
    }

    [Theory]
    [InlineData("Basic")]
    [InlineData("basic")]
    [InlineData("Basic   ")]
    public async Task AuthenticateClientAsync_WhenTheSchemeHasNoCredentials_Returns401InvalidClient(
        string header
    )
    {
        // A Basic header without credentials is a failed authentication (RFC 6749 §5.2), answered before anything is
        // resolved or counted, as the strict limiter proves.
        HttpContext.Request.Method = HttpMethods.Post;
        HttpContext.Request.Headers.Authorization = header;
        SetupErrorFactory();
        SetupChallengeRealm();
        var handler = CreateHandler();

        var result = await handler.AuthenticateClientAsync(
            MockContext.Object,
            CancellationToken.None
        );

        AssertInvalidClient(result, StatusCodes.Status401Unauthorized);
    }

    [Theory]
    [InlineData("Bearer token-1")]
    [InlineData("Basicdata")]
    [InlineData("Digest username=\"client-1\"")]
    public async Task AuthenticateClientAsync_WhenTheHeaderNamesAnotherScheme_ReturnsUndefined(
        string header
    )
    {
        // Another scheme, or a name that only starts with Basic, is left to another handler.
        HttpContext.Request.Method = HttpMethods.Post;
        HttpContext.Request.Headers.Authorization = header;
        var handler = CreateHandler();

        var result = await handler.AuthenticateClientAsync(
            MockContext.Object,
            CancellationToken.None
        );

        Assert.True(result.IsUndefined);
    }

    [Fact]
    public async Task AuthenticateClientAsync_WhenTheCredentialsHaveNoSecret_Returns401InvalidClient()
    {
        // RFC 7617 credentials are 'user-id:password'; without the colon there is no client_secret to verify, so the
        // strict limiter proves the header is neither asked about nor counted.
        SetupBasicCredentials(ClientId);
        SetupErrorFactory();
        SetupChallengeRealm();
        var handler = CreateHandler();

        var result = await handler.AuthenticateClientAsync(
            MockContext.Object,
            CancellationToken.None
        );

        AssertInvalidClient(result, StatusCodes.Status401Unauthorized);
    }

    [Fact]
    public async Task AuthenticateClientAsync_WhenTheCredentialsAreNotBase64_Returns401InvalidClient()
    {
        // A malformed Basic value is a failed authentication (RFC 6749 §5.2), answered before anything is resolved or
        // counted, as the strict limiter proves.
        HttpContext.Request.Method = HttpMethods.Post;
        HttpContext.Request.Headers.Authorization = "Basic !!!";
        SetupErrorFactory();
        SetupChallengeRealm();
        var handler = CreateHandler();

        var result = await handler.AuthenticateClientAsync(
            MockContext.Object,
            CancellationToken.None
        );

        AssertInvalidClient(result, StatusCodes.Status401Unauthorized);
    }

    [Fact]
    public async Task AuthenticateClientAsync_WhenTheClientIsRegisteredForAnotherMethod_Returns401InvalidClient()
    {
        SetupBasicCredentials($"{ClientId}:presented-secret");
        SetupErrorFactory();
        SetupChallengeRealm();
        var client = CreateClient(
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretPost,
            ceiling: null,
            readsClientId: true
        );
        SetupAttemptAdmitted();
        SetupResolvedClient(client);
        SetupAudit("authentication_method_not_registered");
        SetupFailureCounted();
        var handler = CreateHandler();

        var result = await handler.AuthenticateClientAsync(
            MockContext.Object,
            CancellationToken.None
        );

        AssertInvalidClient(result, StatusCodes.Status401Unauthorized);
    }

    #endregion
}
