// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Connections;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.TokenExchange;
using NCode.Identity.OpenId.Authentication.Tokens;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Jose;
using NCode.Jose.Json;
using NCode.Jwt.Validation;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints.Token.TokenExchange;

public class DefaultSubjectTokenValidatorTests : BaseTests
{
    private const string Token = "subject-token";
    private const string Subject = "subject-1";
    private const string TenantIssuer = "https://op.test/acme";
    private const string UpstreamIssuer = "https://idp.test";

    private Mock<IIssuedTokenValidator> MockIssuedTokenValidator { get; }
    private Mock<IPresentedTokenValidator> MockPresentedTokenValidator { get; }
    private Mock<IConnectionStrategyCatalog> MockCatalog { get; }
    private Mock<OpenIdContext> MockContext { get; }
    private Mock<OpenIdClient> MockClient { get; }
    private Mock<IOpenIdError> MockError { get; }
    private Mock<IOpenIdErrorFactory> MockErrorFactory { get; }
    private List<string> CreatedErrorCodes { get; } = [];
    private List<IConnectionStrategy> Strategies { get; } = [];
    private DefaultSubjectTokenValidator Validator { get; }

    public DefaultSubjectTokenValidatorTests()
    {
        MockIssuedTokenValidator = CreateStrictMock<IIssuedTokenValidator>();
        MockPresentedTokenValidator = CreateStrictMock<IPresentedTokenValidator>();
        MockCatalog = CreateStrictMock<IConnectionStrategyCatalog>();
        MockContext = CreateStrictMock<OpenIdContext>();
        MockClient = CreateStrictMock<OpenIdClient>();
        MockError = CreateLooseMock<IOpenIdError>();
        MockErrorFactory = CreateLooseMock<IOpenIdErrorFactory>();

        Validator = new DefaultSubjectTokenValidator(
            MockIssuedTokenValidator.Object,
            MockPresentedTokenValidator.Object,
            MockCatalog.Object
        );
    }

    #region Scaffolding

    private void AddStrategyReadingIssuer(string? issuer)
    {
        var mockStrategy = CreateStrictMock<IPresentedTokenStrategy>();
        var readIssuer = issuer;
        mockStrategy
            .Setup(x => x.TryReadIssuer(Token, out readIssuer))
            .Returns(issuer is not null)
            .Verifiable();
        Strategies.Add(mockStrategy.Object);
        if (issuer is not null)
        {
            SetupTenant();
        }
    }

    private void SetupTenant()
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.SetupGet(x => x.Issuer).Returns(TenantIssuer).Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
    }

    private void SetupCatalog() =>
        MockCatalog.SetupGet(x => x.Strategies).Returns(() => Strategies).Verifiable();

    private ResolvedConnection CreateConnection()
    {
        var projection = new PersistedConnectionBuilder
        {
            TenantId = "tenant-1",
            ConnectionId = "id-upstream",
            Name = "upstream",
            DisplayName = "upstream",
            Options = JsonElements.EmptyObject,
        }.BuildSignInProjection();

        return new ResolvedConnection
        {
            Connection = projection,
            Strategy = CreateStrictMock<IPresentedTokenStrategy>().Object,
            Settings = CreateLooseMock<IReadOnlySettingCollection>().Object,
        };
    }

    private void SetupPresentedValidation(
        PresentedTokenValidationResult result,
        string? connectionName
    ) =>
        MockPresentedTokenValidator
            .Setup(x =>
                x.ValidateAsync(
                    MockContext.Object,
                    MockClient.Object,
                    Token,
                    OpenIdProtocol.TokenTypeIdentifiers.Jwt,
                    PresentedTokenUses.SubjectToken,
                    connectionName,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();

    private void SetupErrorFactory() =>
        MockContext.SetupGet(x => x.ErrorFactory).Returns(MockErrorFactory.Object).Verifiable();

    // Only a path that fails creates an error.
    private void SetupErrorCreation() =>
        MockErrorFactory
            .Setup(x => x.Create(It.IsAny<string>()))
            .Callback((string errorCode) => CreatedErrorCodes.Add(errorCode))
            .Returns(MockError.Object)
            .Verifiable();

    private static JwtValidationResult ValidResult() =>
        TestJwtValidationResults.Valid(
            new Dictionary<string, object> { [JoseClaimNames.Payload.Sub] = Subject }
        );

    private void SetupAccessTokenValidation(JwtValidationResult result) =>
        MockIssuedTokenValidator
            .Setup(x =>
                x.ValidateAccessTokenAsync(
                    MockContext.Object,
                    Token,
                    It.Is<AccessTokenValidationOptions>(options =>
                        options.RequiredAudiences.Count == 0
                        && options.AdditionalDecryptionKeys.Count == 0
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();

    private void SetupIdTokenValidation(JwtValidationResult result) =>
        MockIssuedTokenValidator
            .Setup(x =>
                x.ValidateIdTokenAsync(MockContext.Object, Token, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(result)
            .Verifiable();

    private async ValueTask<SubjectTokenValidationResult> ValidateAsync(
        string tokenTypeIdentifier,
        CancellationToken cancellationToken
    )
    {
        SetupCatalog();
        SetupErrorFactory();
        return await Validator.ValidateAsync(
            MockContext.Object,
            MockClient.Object,
            Token,
            tokenTypeIdentifier,
            connectionName: null,
            cancellationToken
        );
    }

    #endregion

    #region ValidateAsync Tests

    [Fact]
    public async Task ValidateAsync_WhenTokenTypeNotJwt_ReturnsFailWithoutValidatingJwt()
    {
        SetupErrorCreation();
        var result = await ValidateAsync(
            "urn:ietf:params:oauth:token-type:saml2",
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Same(MockError.Object, result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WhenAnAccessTokenIsValid_ReturnsItsPrincipal()
    {
        SetupAccessTokenValidation(ValidResult());

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            CancellationToken.None
        );

        Assert.True(result.IsValid);
        Assert.Equal(Subject, result.Principal?.FindFirst(JoseClaimNames.Payload.Sub)?.Value);
        Assert.Equal(OpenIdProtocol.TokenTypeIdentifiers.AccessToken, result.TokenTypeIdentifier);
    }

    [Fact]
    public async Task ValidateAsync_WhenAnAccessTokenIsInvalid_FailsWithoutTryingTheIdTokenPolicy()
    {
        SetupErrorCreation();
        SetupAccessTokenValidation(TestJwtValidationResults.Invalid(Token));

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Same(MockError.Object, result.Error);
    }

    // See RFC 8693 §2.2.2.
    [Fact]
    public async Task ValidateAsync_WhenTheTokenIsInvalid_AnswersInvalidRequest()
    {
        SetupErrorCreation();
        SetupIdTokenValidation(TestJwtValidationResults.Invalid(Token));

        await ValidateAsync(OpenIdProtocol.TokenTypeIdentifiers.IdToken, CancellationToken.None);

        var errorCode = Assert.Single(CreatedErrorCodes);
        Assert.True(
            errorCode == OpenIdProtocol.ErrorCodes.InvalidRequest,
            $"An invalid input token is answered with {errorCode}."
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenAnIdTokenIsValid_ReturnsItsPrincipal()
    {
        SetupIdTokenValidation(ValidResult());

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.IdToken,
            CancellationToken.None
        );

        Assert.True(result.IsValid);
        Assert.Equal(Subject, result.Principal?.FindFirst(JoseClaimNames.Payload.Sub)?.Value);
    }

    [Fact]
    public async Task ValidateAsync_WhenAJwtIsAnAccessToken_DoesNotTryTheIdTokenPolicy()
    {
        SetupAccessTokenValidation(ValidResult());

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.Jwt,
            CancellationToken.None
        );

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_WhenAJwtIsAnIdToken_AcceptsIt()
    {
        SetupAccessTokenValidation(TestJwtValidationResults.Invalid(Token));
        SetupIdTokenValidation(ValidResult());

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.Jwt,
            CancellationToken.None
        );

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_WhenAJwtIsNeitherAnAccessTokenNorAnIdToken_Fails()
    {
        SetupErrorCreation();
        SetupAccessTokenValidation(TestJwtValidationResults.Invalid(Token));
        SetupIdTokenValidation(TestJwtValidationResults.Invalid(Token));

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.Jwt,
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Same(MockError.Object, result.Error);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheTokenIsUnreadable_GoesToTheIssuedTokenValidator()
    {
        AddStrategyReadingIssuer(null);
        SetupAccessTokenValidation(ValidResult());

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            CancellationToken.None
        );

        Assert.True(result.IsValid);
        Assert.Null(result.Connection);
        MockPresentedTokenValidator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ValidateAsync_WhenTheTokenIsOfTheTenantsIssuer_GoesToTheIssuedTokenValidator()
    {
        AddStrategyReadingIssuer(TenantIssuer);
        SetupAccessTokenValidation(ValidResult());

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.AccessToken,
            CancellationToken.None
        );

        Assert.True(result.IsValid);
        MockPresentedTokenValidator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ValidateAsync_WhenAnotherIssuerIssuedTheToken_GoesToThePresentedTokenValidator()
    {
        AddStrategyReadingIssuer(UpstreamIssuer);
        SetupCatalog();
        var connection = CreateConnection();
        var principal = new ClaimsPrincipal(new ClaimsIdentity());
        SetupPresentedValidation(
            PresentedTokenValidationResult.Success(connection, principal, JsonElements.EmptyObject),
            "upstream"
        );

        var result = await Validator.ValidateAsync(
            MockContext.Object,
            MockClient.Object,
            Token,
            OpenIdProtocol.TokenTypeIdentifiers.Jwt,
            "upstream",
            CancellationToken.None
        );

        Assert.True(result.IsValid);
        Assert.Same(connection, result.Connection);
        Assert.Same(principal, result.Principal);
        Assert.Equal(OpenIdProtocol.TokenTypeIdentifiers.Jwt, result.TokenTypeIdentifier);
        MockPresentedTokenValidator.Verify();
        MockIssuedTokenValidator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ValidateAsync_WhenThePresentedTokenFails_AnswersTheOneDescription()
    {
        AddStrategyReadingIssuer(UpstreamIssuer);
        SetupErrorCreation();
        SetupPresentedValidation(
            PresentedTokenValidationResult.Fail("invalid_signature", connection: null),
            connectionName: null
        );

        var result = await ValidateAsync(
            OpenIdProtocol.TokenTypeIdentifiers.Jwt,
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Same(MockError.Object, result.Error);
        var errorCode = Assert.Single(CreatedErrorCodes);
        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidRequest, errorCode);
    }

    #endregion

    #region ValidateActorAsync Tests

    [Fact]
    public async Task ValidateActorAsync_WhenAnotherIssuerIssuedTheToken_NeverCallsThePresentedTokenValidator()
    {
        // The catalog has no setup, so a read of it fails the test.
        SetupErrorFactory();
        SetupErrorCreation();
        SetupAccessTokenValidation(TestJwtValidationResults.Invalid(Token));
        SetupIdTokenValidation(TestJwtValidationResults.Invalid(Token));

        var result = await Validator.ValidateActorAsync(
            MockContext.Object,
            MockClient.Object,
            Token,
            OpenIdProtocol.TokenTypeIdentifiers.Jwt,
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        MockPresentedTokenValidator.VerifyNoOtherCalls();
    }

    #endregion
}
