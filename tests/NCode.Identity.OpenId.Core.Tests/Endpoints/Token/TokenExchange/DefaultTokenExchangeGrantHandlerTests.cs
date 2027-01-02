// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Messages;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.TokenExchange;
using NCode.Identity.OpenId.Authentication.ResourceServers;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Authentication.Tokens;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Settings;
using NCode.Jose;
using NCode.Mediator;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints.Token.TokenExchange;

public class DefaultTokenExchangeGrantHandlerTests : BaseTests
{
    private const string RequesterClientId = "requester";
    private const string ConnectionId = "connection-1";
    private const string ConnectionName = "employees";

    private static DateTimeOffset UtcNow { get; } = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider TimeProvider { get; } = new(UtcNow);
    private Mock<ITokenService> MockTokenService { get; }
    private Mock<ISubjectTokenValidator> MockSubjectTokenValidator { get; }
    private Mock<IPrincipalResolver> MockPrincipalResolver { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IClientScopeService> MockClientScopeService { get; }
    private Mock<IClientPrincipalResolver> MockClientPrincipalResolver { get; }
    private Mock<IConnectionResolver> MockConnectionResolver { get; }
    private List<string> CreatedErrorCodes { get; } = [];
    private DefaultTokenExchangeGrantHandler Handler { get; }

    public DefaultTokenExchangeGrantHandlerTests()
    {
        MockTokenService = CreateStrictMock<ITokenService>();
        MockSubjectTokenValidator = CreateStrictMock<ISubjectTokenValidator>();
        MockPrincipalResolver = CreateStrictMock<IPrincipalResolver>();
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockClientScopeService = CreateStrictMock<IClientScopeService>();
        MockClientPrincipalResolver = CreateStrictMock<IClientPrincipalResolver>();
        MockConnectionResolver = CreateStrictMock<IConnectionResolver>();
        Handler = new DefaultTokenExchangeGrantHandler(
            TimeProvider,
            MockTokenService.Object,
            MockSubjectTokenValidator.Object,
            MockPrincipalResolver.Object,
            MockStoreManagerFactory.Object,
            MockClientScopeService.Object,
            MockClientPrincipalResolver.Object,
            MockConnectionResolver.Object
        );
    }

    #region Helpers

    private static JsonElement Payload(string json) => JsonElement.Parse(json);

    private (Mock<OpenIdContext> Context, Mock<IOpenIdError> Error) SetupContextWithErrorFactory()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockErrorFactory = CreateLooseMock<IOpenIdErrorFactory>();
        var mockError = CreateLooseMock<IOpenIdError>();
        var mockMediator = CreateStrictMock<IMediator>();

        mockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        mockErrorFactory
            .Setup(x => x.Create(It.IsAny<string>()))
            .Callback((string errorCode) => CreatedErrorCodes.Add(errorCode))
            .Returns(mockError.Object);

        return (mockContext, mockError);
    }

    // RFC 8693 §2.2.2 answers an input token that is invalid or refused by a policy with invalid_request.
    private void AssertIsInvalidRequest(Mock<IOpenIdError> mockError, IOpenIdResponse result)
    {
        Assert.Same(mockError.Object, result);
        var errorCode = Assert.Single(CreatedErrorCodes);
        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidRequest, errorCode);
    }

    // The request parameters in the order the handler reads them; it stops at the first one that settles its answer.
    private enum RequestReads
    {
        SubjectToken,
        SubjectTokenType,
        RequestedTokenType,
        ActorToken,
    }

    private Mock<ITokenRequest> SetupTokenRequest(
        string? subjectToken = "subject.jwt",
        string? subjectTokenType = OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
        string? actorToken = null,
        string? actorTokenType = null,
        string? requestedTokenType = null,
        string? connection = null,
        RequestReads readsThrough = RequestReads.ActorToken
    )
    {
        var mock = CreateStrictMock<ITokenRequest>();
        mock.SetupGet(x => x.SubjectToken).Returns(subjectToken).Verifiable();
        if (readsThrough >= RequestReads.SubjectTokenType)
        {
            mock.SetupGet(x => x.SubjectTokenType).Returns(subjectTokenType).Verifiable();
            mock.SetupGet(x => x.Connection).Returns(connection);
        }

        if (readsThrough >= RequestReads.RequestedTokenType)
        {
            mock.SetupGet(x => x.RequestedTokenType).Returns(requestedTokenType).Verifiable();
        }

        if (readsThrough >= RequestReads.ActorToken)
        {
            mock.SetupGet(x => x.ActorToken).Returns(actorToken).Verifiable();
            // The actor token's type is read only when an actor token is presented.
            if (actorToken is not null)
            {
                mock.SetupGet(x => x.ActorTokenType).Returns(actorTokenType).Verifiable();
            }
        }

        return mock;
    }

    // The requester's client id is read once its subject token has been validated.
    private Mock<OpenIdClient> SetupConfidentialClient(bool readsClientId = true)
    {
        var mock = CreateStrictMock<OpenIdClient>();
        mock.SetupGet(x => x.IsConfidential).Returns(true).Verifiable();
        if (readsClientId)
        {
            mock.SetupGet(x => x.ClientId).Returns(RequesterClientId).Verifiable();
        }

        return mock;
    }

    private ClaimsPrincipal SetupSubjectValidatorSuccess(
        string token,
        string payloadJson,
        params Claim[] claims
    )
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims));
        MockSubjectTokenValidator
            .Setup(x =>
                x.ValidateAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    token,
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                new ValueTask<SubjectTokenValidationResult>(
                    SubjectTokenValidationResult.Success(
                        principal,
                        Payload(payloadJson),
                        OpenIdProtocol.TokenTypeIdentifiers.AccessToken
                    )
                )
            )
            .Verifiable();
        return principal;
    }

    private ClaimsPrincipal SetupActorValidatorSuccess(
        string token,
        string payloadJson,
        params Claim[] claims
    )
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims));
        MockSubjectTokenValidator
            .Setup(x =>
                x.ValidateActorAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    token,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                new ValueTask<SubjectTokenValidationResult>(
                    SubjectTokenValidationResult.Success(
                        principal,
                        Payload(payloadJson),
                        OpenIdProtocol.TokenTypeIdentifiers.AccessToken
                    )
                )
            )
            .Verifiable();
        return principal;
    }

    // A subject token that names no client acting for itself, read once the requester is entitled to the token.
    private void SetupNoActingClient() => SetupActingClient(null);

    private void SetupActingClient(PersistedClient? client) =>
        MockClientPrincipalResolver
            .Setup(x =>
                x.GetActingClientOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<PersistedClient?>(client))
            .Verifiable();

    // The principal the subject token's subject names, read once every check of the input tokens has passed.
    private void SetupPrincipalResolution(string? principalId)
    {
        var mockStoreManager = CreateStrictMock<IStoreManager>();
        mockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IStoreManager>(mockStoreManager.Object))
            .Verifiable();

        MockPrincipalResolver
            .Setup(x =>
                x.ResolvePrincipalIdOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<IStoreManager>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<string?>(principalId))
            .Verifiable();
    }

    // The connection of the name the subject token carries as idp, read once the subject's principal is known.
    private void SetupConnectionOfTheName(ResolvedConnection? connection) =>
        MockConnectionResolver
            .Setup(x =>
                x.GetByNameOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    ConnectionName,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(connection)
            .Verifiable();

    private ResolvedConnection CreateConnection() =>
        new()
        {
            Connection = new PersistedConnectionBuilder
            {
                ConnectionId = ConnectionId,
                Name = ConnectionName,
            }.BuildSignInProjection(),
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

    // Runs an exchange whose input tokens are valid up to the validation of its subject, and gets that subject.
    private async ValueTask<SubjectAuthentication> GetValidatedSubjectAsync(
        Mock<OpenIdContext> mockContext,
        CancellationToken cancellationToken
    )
    {
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest();

        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.SetupGet(x => x.TenantId).Returns("tenant-1").Verifiable();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockContext
            .Setup(x => x.NormalizeSubjectId(It.IsAny<ClaimsPrincipal>(), "principal-1"))
            .Returns((ClaimsPrincipal subject, string _) => subject)
            .Verifiable();

        ValidateTokenGrantCommand<TokenExchangeGrant>? captured = null;
        Mock.Get(mockContext.Object.Mediator)
            .Setup(x =>
                x.SendAsync(
                    It.IsAny<ValidateTokenGrantCommand<TokenExchangeGrant>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (ValidateTokenGrantCommand<TokenExchangeGrant> command, CancellationToken _) =>
                    captured = command
            )
            .ThrowsAsync(new InvalidOperationException("stop"))
            .Verifiable();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Handler.HandleAsync(
                mockContext.Object,
                mockClient.Object,
                mockTokenRequest.Object,
                ProofOfPossessionBinding.Unbound,
                cancellationToken
            )
        );

        Assert.NotNull(captured);
        return captured.Value.Grant.SubjectAuthentication;
    }

    private static PersistedClient CreateClient() =>
        new PersistedClientBuilder
        {
            ClientId = "subject-client",
            PrincipalId = "subject-principal",
        }.Build();

    #endregion

    #region GrantTypes

    [Fact]
    public void GrantTypes_Always_ContainsTokenExchange()
    {
        Assert.Contains(OpenIdProtocol.GrantTypes.TokenExchange, Handler.GrantTypes);
    }

    #endregion

    #region Request validation

    [Fact]
    public async Task HandleAsync_WhenClientNotConfidential_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        var mockClient = CreateStrictMock<OpenIdClient>();
        mockClient.SetupGet(x => x.IsConfidential).Returns(false).Verifiable();
        var mockTokenRequest = CreateStrictMock<ITokenRequest>();

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        Assert.Same(mockError.Object, result);
    }

    [Fact]
    public async Task HandleAsync_WhenSubjectTokenMissing_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        var mockClient = SetupConfidentialClient(readsClientId: false);
        var mockTokenRequest = SetupTokenRequest(
            subjectToken: null,
            readsThrough: RequestReads.SubjectToken
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenSubjectTokenTypeMissing_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        var mockClient = SetupConfidentialClient(readsClientId: false);
        var mockTokenRequest = SetupTokenRequest(
            subjectTokenType: null,
            readsThrough: RequestReads.SubjectTokenType
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenSubjectTokenInvalid_ReturnsValidatorError()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        var mockClient = SetupConfidentialClient(readsClientId: false);
        var mockTokenRequest = SetupTokenRequest(readsThrough: RequestReads.SubjectTokenType);
        var mockValidatorError = CreateLooseMock<IOpenIdError>();

        MockSubjectTokenValidator
            .Setup(x =>
                x.ValidateAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    "subject.jwt",
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                new ValueTask<SubjectTokenValidationResult>(
                    SubjectTokenValidationResult.Fail(mockValidatorError.Object)
                )
            )
            .Verifiable();

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        Assert.Same(mockValidatorError.Object, result);
    }

    [Fact]
    public async Task HandleAsync_WhenTheRequestNamesAConnection_PassesItToTheSubjectTokenValidator()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        var mockClient = SetupConfidentialClient(readsClientId: false);
        var mockTokenRequest = SetupTokenRequest(
            connection: "upstream",
            readsThrough: RequestReads.SubjectTokenType
        );
        var mockValidatorError = CreateLooseMock<IOpenIdError>();

        MockSubjectTokenValidator
            .Setup(x =>
                x.ValidateAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    "subject.jwt",
                    It.IsAny<string>(),
                    "upstream",
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                new ValueTask<SubjectTokenValidationResult>(
                    SubjectTokenValidationResult.Fail(mockValidatorError.Object)
                )
            )
            .Verifiable();

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        Assert.Same(mockValidatorError.Object, result);
        MockSubjectTokenValidator.Verify();
    }

    [Fact]
    public async Task HandleAsync_WhenRequesterNotEntitledToSubjectToken_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(readsThrough: RequestReads.SubjectTokenType);

        // client_id names a different client and there is no audience, so the requester is not entitled.
        SetupSubjectValidatorSuccess("subject.jwt", """{"sub":"alice","client_id":"other"}""");

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenRequestedTokenTypeUnsupported_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(
            requestedTokenType: "urn:ietf:params:oauth:token-type:saml2",
            readsThrough: RequestReads.RequestedTokenType
        );

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenRefreshTokenRequestedButNotAllowed_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        mockSettings
            .Setup(x => x.GetValue(It.IsAny<SettingKey<bool>>()))
            .Returns(false)
            .Verifiable();
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();

        var mockTokenRequest = SetupTokenRequest(
            requestedTokenType: OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
            readsThrough: RequestReads.RequestedTokenType
        );

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenRefreshTokenRequestedAndSubjectHasNoAuthTime_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        mockSettings
            .Setup(x => x.GetValue(It.IsAny<SettingKey<bool>>()))
            .Returns(true)
            .Verifiable();
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();

        var mockTokenRequest = SetupTokenRequest(
            requestedTokenType: OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
            readsThrough: RequestReads.RequestedTokenType
        );

        // The subject token carries no auth_time, so there is no authentication to bound the refresh token by.
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenRefreshTokenRequestedAndAuthenticationIsPastTheHorizon_ReturnsError()
    {
        var authTime = UtcNow - TimeSpan.FromDays(31);

        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        mockSettings
            .Setup(x => x.GetValue(It.IsAny<SettingKey<bool>>()))
            .Returns(true)
            .Verifiable();
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.RefreshTokenLifetime))
            .Returns(TimeSpan.FromDays(30))
            .Verifiable();
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();

        var mockTokenRequest = SetupTokenRequest(
            requestedTokenType: OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
            readsThrough: RequestReads.RequestedTokenType
        );

        // The authentication is 31 days old and a refresh family lasts 30 days, so exchange cannot start a new one.
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}","auth_time":{{authTime.ToUnixTimeSeconds()}}}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    #endregion

    #region Delegation

    [Fact]
    public async Task HandleAsync_WhenActorTokenTypeMissing_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(actorToken: "actor.jwt", actorTokenType: null);

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenSubjectAndActorAreSame_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(
            actorToken: "actor.jwt",
            actorTokenType: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
        );

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );
        SetupActorValidatorSuccess(
            "actor.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenSubjectTokenDoesNotAuthorizeActor_ReturnsError()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(
            actorToken: "actor.jwt",
            actorTokenType: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
        );

        // The subject token carries no may_act claim, so the presented actor is not authorized to act for it.
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );
        SetupActorValidatorSuccess(
            "actor.jwt",
            $$"""{"sub":"service-agent","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenRequesterNotEntitledToActorToken_ReturnsInvalidRequest()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(
            actorToken: "actor.jwt",
            actorTokenType: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
        );

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );
        SetupActorValidatorSuccess("actor.jwt", """{"sub":"service-agent","client_id":"other"}""");

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenActorTokenHasNoSubject_ReturnsInvalidRequest()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(
            actorToken: "actor.jwt",
            actorTokenType: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
        );

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}"}"""
        );
        SetupActorValidatorSuccess("actor.jwt", $$"""{"client_id":"{{RequesterClientId}}"}""");

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Theory]
    [InlineData("""{"sub":"another-agent"}""")]
    [InlineData("""{"sub":"service-agent","client_id":"other"}""")]
    [InlineData("""{"sub":"service-agent","iss":"https://other.example"}""")]
    public async Task HandleAsync_WhenMayActNamesAnotherActor_ReturnsInvalidRequest(string mayAct)
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(
            actorToken: "actor.jwt",
            actorTokenType: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
        );

        // The handler reads the tenant only for a may_act that names an issuer.
        if (mayAct.Contains("iss", StringComparison.Ordinal))
        {
            var mockTenant = CreateStrictMock<OpenIdTenant>();
            mockTenant.SetupGet(x => x.Issuer).Returns("https://issuer.example").Verifiable();
            mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        }

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"alice","client_id":"{{RequesterClientId}}","may_act":{{mayAct}}}"""
        );
        SetupActorValidatorSuccess(
            "actor.jwt",
            $$"""{"sub":"service-agent","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    #endregion

    #region Subject

    [Fact]
    public async Task HandleAsync_WhenTheSubjectTokenIsAClientActingForItself_ReturnsInvalidRequest()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupActingClient(CreateClient());
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest(readsThrough: RequestReads.SubjectTokenType);

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"sub":"subject-principal","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectNamesNoKnownPrincipal_ReturnsInvalidRequest()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var mockClient = SetupConfidentialClient();
        var mockTokenRequest = SetupTokenRequest();

        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"client_id":"{{RequesterClientId}}","sub":"subject-1"}"""
        );
        SetupPrincipalResolution(null);

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectTokenIsValid_ValidatesTheSubjectAsOneOfThisTenant()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"client_id":"{{RequesterClientId}}","sub":"subject-1"}"""
        );
        SetupPrincipalResolution("principal-1");

        var subject = await GetValidatedSubjectAsync(mockContext, CancellationToken.None);

        Assert.Equal(
            "tenant-1",
            subject.AuthenticationProperties.GetString(
                OpenIdConstants.AuthenticationPropertyItems.TenantId
            )
        );
        Assert.Null(subject.Subject.FindFirst(ConnectionClaimTypes.Connection));
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectTokenNamesItsConnection_ValidatesTheSubjectWithThatConnection()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var validated = SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"client_id":"{{RequesterClientId}}","sub":"subject-1"}""",
            new Claim(JoseClaimNames.Payload.Idp, ConnectionName)
        );
        SetupPrincipalResolution("principal-1");
        SetupConnectionOfTheName(CreateConnection());
        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        mockEnvironment
            .Setup(x => x.GetSubjectIdentity(It.IsAny<ClaimsPrincipal>()))
            .Returns((ClaimsPrincipal principal) => principal.Identities.First())
            .Verifiable();
        mockContext.SetupGet(x => x.Environment).Returns(mockEnvironment.Object).Verifiable();

        var subject = await GetValidatedSubjectAsync(mockContext, CancellationToken.None);

        var connectionClaim = Assert.Single(
            subject.Subject.FindAll(ConnectionClaimTypes.Connection)
        );
        Assert.Equal(ConnectionId, connectionClaim.Value);
        Assert.Null(validated.FindFirst(ConnectionClaimTypes.Connection));
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectTokenCarriesItsConnection_KeepsItWithoutReadingTheName()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"client_id":"{{RequesterClientId}}","sub":"subject-1"}""",
            new Claim(JoseClaimNames.Payload.Idp, ConnectionName),
            new Claim(ConnectionClaimTypes.Connection, ConnectionId)
        );
        SetupPrincipalResolution("principal-1");

        var subject = await GetValidatedSubjectAsync(mockContext, CancellationToken.None);

        var connectionClaim = Assert.Single(
            subject.Subject.FindAll(ConnectionClaimTypes.Connection)
        );
        Assert.Equal(ConnectionId, connectionClaim.Value);
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectTokenNamesAnUnknownConnection_ReturnsInvalidRequest()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"client_id":"{{RequesterClientId}}","sub":"subject-1"}""",
            new Claim(JoseClaimNames.Payload.Idp, ConnectionName)
        );
        SetupPrincipalResolution("principal-1");
        SetupConnectionOfTheName(null);

        var result = await Handler.HandleAsync(
            mockContext.Object,
            SetupConfidentialClient().Object,
            SetupTokenRequest().Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    #endregion

    #region Presented tokens

    private const string TenantIssuer = "https://tenant.test";
    private const string UpstreamIssuer = "https://upstream.test";

    private static long UtcNowSeconds { get; } = UtcNow.ToUnixTimeSeconds();

    private ClaimsPrincipal SetupPresentedSubjectValidatorSuccess(
        ResolvedConnection connection,
        string payloadJson
    )
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "upstream-sub")]));
        MockSubjectTokenValidator
            .Setup(x =>
                x.ValidateAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    "subject.jwt",
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                new ValueTask<SubjectTokenValidationResult>(
                    SubjectTokenValidationResult.Presented(
                        connection,
                        principal,
                        Payload(payloadJson),
                        OpenIdProtocol.TokenTypeIdentifiers.AccessToken
                    )
                )
            )
            .Verifiable();
        return principal;
    }

    private void SetupPresentedPrincipalResolution(ResolvedConnection connection)
    {
        MockPrincipalResolver
            .Setup(x =>
                x.ResolvePrincipalIdAsync(
                    It.IsAny<OpenIdContext>(),
                    It.Is<ConnectionIdentity>(identity =>
                        ReferenceEquals(identity.Connection, connection)
                        && identity.Subject == "upstream-sub"
                        && identity.Issuer == UpstreamIssuer
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<string>("principal-1"))
            .Verifiable();
    }

    private void SetupTenantAndEnvironment(Mock<OpenIdContext> mockContext)
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.SetupGet(x => x.TenantId).Returns("tenant-1");
        mockTenant.SetupGet(x => x.Issuer).Returns(TenantIssuer);
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object);
        mockContext
            .Setup(x => x.NormalizeSubjectId(It.IsAny<ClaimsPrincipal>(), "principal-1"))
            .Returns((ClaimsPrincipal subject, string _) => subject);
    }

    // Runs an exchange up to the token service, which it stops there, and gets the request it was asked to issue.
    private async ValueTask<CreateSecurityTokenRequest> GetIssuedRequestAsync(
        Mock<OpenIdContext> mockContext,
        Mock<ITokenRequest> mockTokenRequest,
        string requestedTokenType,
        bool presented,
        bool readsClientId,
        CancellationToken cancellationToken
    )
    {
        SetupTenantAndEnvironment(mockContext);
        var mockEnvironment = CreateLooseMock<OpenIdEnvironment>();
        mockEnvironment
            .Setup(x => x.GetSubjectIdentity(It.IsAny<ClaimsPrincipal>()))
            .Returns((ClaimsPrincipal principal) => principal.Identities.First());
        mockContext.SetupGet(x => x.Environment).Returns(mockEnvironment.Object);
        if (presented)
        {
            mockContext
                .Setup(x => x.GetSubjectId(It.IsAny<ClaimsPrincipal>()))
                .Returns("upstream-sub");
        }

        mockTokenRequest.SetupGet(x => x.Scopes).Returns(["read"]);
        mockTokenRequest.SetupGet(x => x.Resources).Returns((List<string>?)null);
        mockTokenRequest.SetupGet(x => x.Audience).Returns((List<string>?)null);

        Mock.Get(mockContext.Object.Mediator)
            .Setup(x =>
                x.SendAsync(
                    It.IsAny<ValidateTokenGrantCommand<TokenExchangeGrant>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask);

        CreateSecurityTokenRequest? captured = null;
        MockTokenService
            .Setup(x =>
                x.CreateAccessTokenAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    It.IsAny<CreateSecurityTokenRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    OpenIdClient _,
                    CreateSecurityTokenRequest request,
                    CancellationToken _
                ) => captured = request
            )
            .ThrowsAsync(new InvalidOperationException("stop"));
        MockTokenService
            .Setup(x =>
                x.CreateIdTokenAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    It.IsAny<CreateSecurityTokenRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    OpenIdClient _,
                    CreateSecurityTokenRequest request,
                    CancellationToken _
                ) => captured = request
            )
            .ThrowsAsync(new InvalidOperationException("stop"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Handler.HandleAsync(
                mockContext.Object,
                SetupConfidentialClient(readsClientId).Object,
                mockTokenRequest.Object,
                ProofOfPossessionBinding.Unbound,
                cancellationToken
            )
        );

        return captured
            ?? throw new InvalidOperationException(
                "The token service was not asked to issue a token."
            );
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectTokenIsPresented_ResolvesItsSubjectThroughItsConnection()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        var connection = CreateConnection();
        SetupNoActingClient();
        // The client is named neither by client_id nor by aud: the connection's judgment is the entitlement.
        SetupPresentedSubjectValidatorSuccess(
            connection,
            $$"""{"sub":"upstream-sub","iss":"{{UpstreamIssuer}}","client_id":"another","aud":"elsewhere"}"""
        );
        SetupPresentedPrincipalResolution(connection);

        var request = await GetIssuedRequestAsync(
            mockContext,
            SetupTokenRequest(),
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            presented: true,
            readsClientId: false,
            CancellationToken.None
        );

        Assert.Null(request.ExpiresNoLaterThan);
        Assert.NotNull(request.ExtraPayloadClaims);
        Assert.Equal(true, request.ExtraPayloadClaims[ConnectionClaimTypes.Presented]);
        var subject = request.SubjectAuthentication?.Subject;
        Assert.NotNull(subject);
        var connectionClaim = Assert.Single(subject.FindAll(ConnectionClaimTypes.Connection));
        Assert.Equal(ConnectionId, connectionClaim.Value);
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectTokenIsPresentedAndARefreshTokenIsRequested_RefusesBeforeResolvingAPrincipal()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        SetupPresentedSubjectValidatorSuccess(
            CreateConnection(),
            $$"""{"sub":"upstream-sub","iss":"{{UpstreamIssuer}}"}"""
        );
        var mockClient = SetupConfidentialClient(readsClientId: false);
        var mockSettings = CreateLooseMock<IReadOnlySettingCollection>();
        mockSettings.Setup(x => x.GetValue(It.IsAny<SettingKey<bool>>())).Returns(true);
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object);
        var mockTokenRequest = SetupTokenRequest(
            requestedTokenType: OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
            readsThrough: RequestReads.RequestedTokenType
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenAPresentedTokensMayActLacksTheTenantsIssuer_ReturnsInvalidRequest()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupTenantAndEnvironment(mockContext);
        SetupNoActingClient();
        SetupPresentedSubjectValidatorSuccess(
            CreateConnection(),
            $$"""{"sub":"upstream-sub","iss":"{{UpstreamIssuer}}","may_act":{"sub":"service-agent"} }"""
        );
        SetupActorValidatorSuccess(
            "actor.jwt",
            $$"""{"sub":"service-agent","client_id":"{{RequesterClientId}}"}"""
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            SetupConfidentialClient().Object,
            SetupTokenRequest(
                actorToken: "actor.jwt",
                actorTokenType: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
            ).Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenAPresentedTokensMayActNamesTheTenantsIssuer_AuthorizesTheActorWithoutCopyingItsAct()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        var connection = CreateConnection();
        SetupNoActingClient();
        SetupPresentedSubjectValidatorSuccess(
            connection,
            $$"""
            {"sub":"upstream-sub","iss":"{{UpstreamIssuer}}",
             "may_act":{"sub":"service-agent","iss":"{{TenantIssuer}}"},
             "act":{"sub":"earlier-actor"} }
            """
        );
        SetupPresentedPrincipalResolution(connection);
        SetupActorValidatorSuccess(
            "actor.jwt",
            $$"""{"sub":"service-agent","client_id":"{{RequesterClientId}}"}"""
        );

        var request = await GetIssuedRequestAsync(
            mockContext,
            SetupTokenRequest(
                actorToken: "actor.jwt",
                actorTokenType: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
            ),
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            presented: true,
            readsClientId: true,
            CancellationToken.None
        );

        Assert.NotNull(request.ExtraPayloadClaims);
        var act = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object>>(
            request.ExtraPayloadClaims[JoseClaimNames.Payload.Act]
        );
        Assert.Equal("service-agent", act[JoseClaimNames.Payload.Sub]);
        Assert.DoesNotContain(JoseClaimNames.Payload.Act, act.Keys);
        Assert.Equal(true, request.ExtraPayloadClaims[ConnectionClaimTypes.Presented]);
    }

    [Theory]
    [InlineData(OpenIdProtocol.TokenTypeIdentifiers.AccessToken)]
    [InlineData(OpenIdProtocol.TokenTypeIdentifiers.IdToken)]
    public async Task HandleAsync_WhenTheTenantsTokenCarriesThePresentedClaim_BoundsTheIssuedTokenByItsExpiry(
        string requestedTokenType
    )
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var expiresAt = UtcNowSeconds + 600;
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""
            {"client_id":"{{RequesterClientId}}","sub":"subject-1","exp":{{expiresAt}},
             "urn:ncode:identity:presented":true}
            """,
            new Claim(ConnectionClaimTypes.Connection, ConnectionId)
        );
        SetupPrincipalResolution("principal-1");

        var request = await GetIssuedRequestAsync(
            mockContext,
            SetupTokenRequest(requestedTokenType: requestedTokenType),
            requestedTokenType,
            presented: false,
            readsClientId: true,
            CancellationToken.None
        );

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(expiresAt), request.ExpiresNoLaterThan);
        Assert.NotNull(request.ExtraPayloadClaims);
        Assert.Equal(true, request.ExtraPayloadClaims[ConnectionClaimTypes.Presented]);
    }

    [Fact]
    public async Task HandleAsync_WhenTheTenantsTokenCarriesThePresentedClaimAndARefreshTokenIsRequested_ReturnsInvalidRequest()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""
            {"client_id":"{{RequesterClientId}}","sub":"subject-1","exp":{{UtcNowSeconds + 600}},
             "urn:ncode:identity:presented":true}
            """
        );
        var mockClient = SetupConfidentialClient();
        var mockSettings = CreateLooseMock<IReadOnlySettingCollection>();
        mockSettings.Setup(x => x.GetValue(It.IsAny<SettingKey<bool>>())).Returns(true);
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object);
        var mockTokenRequest = SetupTokenRequest(
            requestedTokenType: OpenIdProtocol.TokenTypeIdentifiers.RefreshToken,
            readsThrough: RequestReads.RequestedTokenType
        );

        var result = await Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenTheTenantsTokenCarriesThePresentedClaimAndHasExpired_ReturnsInvalidRequest()
    {
        var (mockContext, mockError) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""
            {"client_id":"{{RequesterClientId}}","sub":"subject-1","exp":{{UtcNowSeconds}},
             "urn:ncode:identity:presented":true}
            """
        );
        var mockTokenRequest = SetupTokenRequest(readsThrough: RequestReads.RequestedTokenType);

        var result = await Handler.HandleAsync(
            mockContext.Object,
            SetupConfidentialClient().Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            CancellationToken.None
        );

        AssertIsInvalidRequest(mockError, result);
    }

    [Fact]
    public async Task HandleAsync_WhenTheClockPassesTheSubjectsExpiryDuringTheRequest_StillIssuesWithCreatedWhenBeforeTheBound()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        var expiresAt = UtcNowSeconds + 1;
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""
            {"client_id":"{{RequesterClientId}}","sub":"subject-1","exp":{{expiresAt}},
             "urn:ncode:identity:presented":true}
            """,
            new Claim(ConnectionClaimTypes.Connection, ConnectionId)
        );
        var mockStoreManager = CreateStrictMock<IStoreManager>();
        mockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IStoreManager>(mockStoreManager.Object))
            .Verifiable();
        MockPrincipalResolver
            .Setup(x =>
                x.ResolvePrincipalIdOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<IStoreManager>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(() => TimeProvider.Advance(TimeSpan.FromSeconds(2)))
            .Returns(new ValueTask<string?>("principal-1"))
            .Verifiable();

        var request = await GetIssuedRequestAsync(
            mockContext,
            SetupTokenRequest(),
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            presented: false,
            readsClientId: true,
            CancellationToken.None
        );

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(expiresAt), request.ExpiresNoLaterThan);
        Assert.Equal(UtcNow, request.CreatedWhen);
        Assert.True(request.CreatedWhen < request.ExpiresNoLaterThan);
    }

    [Fact]
    public async Task HandleAsync_WhenTheTenantsTokenCarriesNoPresentedClaim_IssuesWithoutItOrABound()
    {
        var (mockContext, _) = SetupContextWithErrorFactory();
        SetupNoActingClient();
        SetupSubjectValidatorSuccess(
            "subject.jwt",
            $$"""{"client_id":"{{RequesterClientId}}","sub":"subject-1","exp":{{UtcNowSeconds + 600}}}""",
            new Claim(ConnectionClaimTypes.Connection, ConnectionId)
        );
        SetupPrincipalResolution("principal-1");

        var request = await GetIssuedRequestAsync(
            mockContext,
            SetupTokenRequest(),
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            presented: false,
            readsClientId: true,
            CancellationToken.None
        );

        Assert.Null(request.ExpiresNoLaterThan);
        Assert.Null(request.ExtraPayloadClaims);
    }

    #endregion
}
