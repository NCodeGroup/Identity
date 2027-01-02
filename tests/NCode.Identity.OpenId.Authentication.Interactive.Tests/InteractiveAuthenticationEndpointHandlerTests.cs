// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Moq;
using NCode.Buffers;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Connections;
using NCode.Identity.OpenId.Authentication.Consent;
using NCode.Identity.OpenId.Authentication.Endpoints.Continue;
using NCode.Identity.OpenId.Authentication.Interactive.RedirectSignIn;
using NCode.Identity.OpenId.Authentication.Passwords;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Registration.AspNetCore;
using NCode.Identity.Settings;
using NCode.Jose;
using NCode.Mediator;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class InteractiveAuthenticationEndpointHandlerTests : IDisposable
{
    private const string Origin = "https://op.example";
    private const string AttemptKey = "second-factor:subject-1";

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private FakeLogger<InteractiveSessionProofRecorder> Logger { get; } = new();

    // The enroller of the sign-in enrollment tests, which the login helper registers with the handler when it is set.
    private IInteractiveSecondFactorEnroller? SignInEnroller { get; set; }

    // The proof recorder logs every exception of its writes, a strict mock's refusal included, so a log entry that no
    // test read and cleared is a write the test doesn't expect.
    public void Dispose()
    {
        MockRepository.Verify();
        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    #region ResolveSafeReturnUrl Tests

    [Fact]
    public void ResolveSafeReturnUrl_WhenLocalPath_ReturnsSamePath()
    {
        var result = InteractiveAuthenticationEndpointHandler.ResolveSafeReturnUrl(
            "/connect/authorize?client_id=mgmt-spa",
            Origin
        );

        Assert.Equal("/connect/authorize?client_id=mgmt-spa", result);
    }

    [Fact]
    public void ResolveSafeReturnUrl_WhenSameOriginAbsoluteUrl_ReturnsSameUrl()
    {
        // The OP's challenge sets an absolute, same-origin continue URL as the return target.
        var returnUrl = $"{Origin}/oauth2/continue?state=abc";

        var result = InteractiveAuthenticationEndpointHandler.ResolveSafeReturnUrl(
            returnUrl,
            Origin
        );

        Assert.Equal(returnUrl, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("//evil.example")] // protocol-relative authority
    [InlineData("/\\evil.example")] // backslash-escaped authority
    [InlineData("/\t/evil.example")] // tab stripped by browsers, leaving a protocol-relative authority
    [InlineData("/\t\\evil.example")] // tab stripped by browsers, leaving a backslash-escaped authority
    [InlineData("/\r\n/evil.example")] // newline stripped by browsers, leaving a protocol-relative authority
    [InlineData("https://evil.example/path")] // cross-origin absolute url
    [InlineData("evil.example")] // no leading slash
    [InlineData("javascript:alert(1)")] // scheme without slash
    public void ResolveSafeReturnUrl_WhenNonLocalOrCrossOrigin_ReturnsRoot(string? returnUrl)
    {
        var result = InteractiveAuthenticationEndpointHandler.ResolveSafeReturnUrl(
            returnUrl,
            Origin
        );

        Assert.Equal("/", result);
    }

    #endregion

    #region BuildMeResponse Tests

    [Fact]
    public void BuildMeResponse_WhenNameClaimPresent_UsesNameAndProjectsSessionClaims()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Name, "Ada Lovelace"),
                    new Claim(JoseClaimNames.Payload.PreferredUsername, "ada"),
                    new Claim(JoseClaimNames.Payload.AuthTime, "1700000000"),
                    new Claim(JoseClaimNames.Payload.Amr, "pwd"),
                    new Claim(JoseClaimNames.Payload.Amr, "mfa"),
                    new Claim(JoseClaimNames.Payload.Idp, "local"),
                    new Claim(JoseClaimNames.Payload.Sid, "session-123"),
                ],
                authenticationType: "cookie"
            )
        );

        var result = InteractiveAuthenticationEndpointHandler.BuildMeResponse(
            principal,
            "subject-1",
            emailVerification: true,
            secondFactors: true
        );

        Assert.Equal("subject-1", result.Subject);
        Assert.Equal("Ada Lovelace", result.Name);
        Assert.Equal(1700000000L, result.AuthTime);
        Assert.Equal(["pwd", "mfa"], result.Amr);
        Assert.Equal("local", result.Idp);
        Assert.Equal("session-123", result.SessionId);
        Assert.True(result.EmailVerification);
        Assert.True(result.SecondFactors);
    }

    [Fact]
    public void BuildMeResponse_WhenNoNameClaim_FallsBackToPreferredUsername()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(JoseClaimNames.Payload.PreferredUsername, "ada")],
                authenticationType: "cookie"
            )
        );

        var result = InteractiveAuthenticationEndpointHandler.BuildMeResponse(
            principal,
            "subject-1",
            emailVerification: false,
            secondFactors: false
        );

        Assert.Equal("ada", result.Name);
    }

    [Fact]
    public void BuildMeResponse_WhenNoNameOrUsername_FallsBackToSubjectAndOmitsOptionalClaims()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([], authenticationType: "cookie"));

        var result = InteractiveAuthenticationEndpointHandler.BuildMeResponse(
            principal,
            "subject-1",
            emailVerification: false,
            secondFactors: false
        );

        Assert.Equal("subject-1", result.Name);
        Assert.Null(result.AuthTime);
        Assert.Empty(result.Amr);
        Assert.Null(result.Idp);
        Assert.Null(result.SessionId);
        Assert.False(result.EmailVerification);
        Assert.False(result.SecondFactors);
    }

    [Fact]
    public void BuildMeResponse_WhenAuthTimeIsNotANumber_ReturnsNullAuthTime()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(JoseClaimNames.Payload.AuthTime, "not-a-number")],
                authenticationType: "cookie"
            )
        );

        var result = InteractiveAuthenticationEndpointHandler.BuildMeResponse(
            principal,
            "subject-1",
            emailVerification: false,
            secondFactors: false
        );

        Assert.Null(result.AuthTime);
    }

    [Fact]
    public void BuildMeResponse_WhenAuthTimeOutOfRange_ReturnsNullAuthTime()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(JoseClaimNames.Payload.AuthTime, "99999999999999")],
                authenticationType: "cookie"
            )
        );

        var result = InteractiveAuthenticationEndpointHandler.BuildMeResponse(
            principal,
            "subject-1",
            emailVerification: false,
            secondFactors: false
        );

        Assert.Null(result.AuthTime);
    }

    [Fact]
    public void BuildMeResponse_WhenAuthTimeIsFractional_ReturnsWholeSeconds()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(JoseClaimNames.Payload.AuthTime, "1700000000.75")],
                authenticationType: "cookie"
            )
        );

        var result = InteractiveAuthenticationEndpointHandler.BuildMeResponse(
            principal,
            "subject-1",
            emailVerification: false,
            secondFactors: false
        );

        Assert.Equal(1700000000L, result.AuthTime);
    }

    #endregion

    #region GetMeAsync Tests

    // The manager is a strict mock, so a read of the credentials fails the test.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetMeAsync_Session_TellsWhetherTheAccountCanHoldSecondFactors(bool canHold)
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var identity = new ClaimsIdentity(
            [
                new Claim(JoseClaimNames.Payload.Sid, "session-1"),
                new Claim(ConnectionClaimTypes.Connection, "connection-1"),
            ],
            authenticationType: "cookie"
        );
        var principal = new ClaimsPrincipal(identity);
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.Setup(x => x.GetSubjectId(principal)).Returns("subject-1").Verifiable();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();
        var ticket = new AuthenticationTicket(
            principal,
            InteractiveAuthenticationDefaults.CookieSchemeName
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.AuthenticateAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName
                )
            )
            .ReturnsAsync(AuthenticateResult.Success(ticket))
            .Verifiable();
        var mockSessionService = MockRepository.Create<ISessionService>();
        mockSessionService
            .Setup(x =>
                x.ValidateAndTouchAsync(
                    mockContext.Object,
                    "session-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true)
            .Verifiable();
        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        mockConnectionResolver
            .Setup(x =>
                x.GetByIdOrDefaultAsync(
                    mockContext.Object,
                    "connection-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(CreateConnection(emailVerificationEnabled: false))
            .Verifiable();
        var mockManager = MockRepository.Create<IInteractiveSecondFactorManager>();
        mockManager
            .Setup(x =>
                x.CanHoldAsync(mockContext.Object, principal, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(canHold)
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            sessionService: mockSessionService.Object,
            secondFactorManager: mockManager.Object
        );
        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        httpContext.Features.Set(mockFeature.Object);

        var result = await handler.GetMeAsync(httpContext);

        var json = Assert.IsType<JsonHttpResult<AccountMeResponse>>(result);
        Assert.NotNull(json.Value);
        Assert.Equal(canHold, json.Value.SecondFactors);
    }

    #endregion

    #region PostForgotPasswordAsync Tests

    [Fact]
    public async Task PostForgotPasswordAsync_WhenTheFormCarriesALanguageTag_MailsInThatLocale()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx, TestLocales.Yy]).Verifiable();
        IUiLocale? carried = TestLocales.Yy;
        mockCatalog.Setup(x => x.TryGet("yy", out carried)).Returns(true).Verifiable();

        var mockSettings = MockRepository.Create<IReadOnlySettingCollection>();
        // The page the end user saw was yy, so the mail is worded in yy, although the browser prefers xx.
        mockCatalog
            .Setup(x =>
                x.Select(
                    mockSettings.Object,
                    It.Is<IEnumerable<string>>(preferences =>
                        preferences.SequenceEqual(new[] { "yy", "xx" }, StringComparer.Ordinal)
                    )
                )
            )
            .Returns(TestLocales.Yy)
            .Verifiable();

        var mockProvider = MockRepository.Create<IReadOnlySettingCollectionProvider>();
        mockProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        mockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var connection = CreateConnection();
        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections { Offered = [connection], Preselected = connection }
            )
            .Verifiable();

        var mockResetter = MockRepository.Create<IInteractivePasswordResetter>();
        mockResetter
            .Setup(x =>
                x.SendResetCodeAsync(
                    mockContext.Object,
                    connection,
                    "alice",
                    TestLocales.Yy,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync("flow-1")
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            passwordResetter: mockResetter.Object,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";
        httpContext.Request.Headers.AcceptLanguage = "xx";

        var result = await handler.PostForgotPasswordAsync(
            httpContext,
            "alice",
            connection: "local",
            returnUrl: null,
            uiLocales: "yy"
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal("/acme/account/password/reset?flow=flow-1&ui_locales=yy", redirect.Url);
    }

    [Fact]
    public async Task PostForgotPasswordAsync_WhenTheConnectionIsRefused_RedirectsBackWithConnectionUnavailable()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections { Offered = [CreateConnection()], Preselected = null }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.PostForgotPasswordAsync(
            httpContext,
            "alice",
            connection: "missing",
            returnUrl: null,
            uiLocales: null
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal("/acme/account/password/forgot?error=connection_unavailable", redirect.Url);
    }

    [Fact]
    public async Task PostForgotPasswordAsync_WhenNoConnectionIsPosted_RedirectsBackWithConnectionRequired()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections
                {
                    Offered = [CreateConnection(name: "one"), CreateConnection(name: "two")],
                    Preselected = null,
                }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.PostForgotPasswordAsync(
            httpContext,
            "alice",
            connection: "",
            returnUrl: null,
            uiLocales: null
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal("/acme/account/password/forgot?error=connection_required", redirect.Url);
    }

    [Fact]
    public async Task PostForgotPasswordAsync_WhenTheDefaultDisablesResetAndTwoOthersEnableIt_BlankPostRedirectsBackWithConnectionRequired()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var defaultConnection = CreateConnection(passwordResetEnabled: false, name: "default");
        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections
                {
                    Offered =
                    [
                        defaultConnection,
                        CreateConnection(name: "one"),
                        CreateConnection(name: "two"),
                    ],
                    Preselected = defaultConnection,
                }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.PostForgotPasswordAsync(
            httpContext,
            "alice",
            connection: "",
            returnUrl: null,
            uiLocales: null
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal("/acme/account/password/forgot?error=connection_required", redirect.Url);
    }

    [Fact]
    public async Task PostForgotPasswordAsync_WhenTheDefaultDisablesResetAndTwoOthersEnableIt_ANamedResettableConnectionProceeds()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockSettings = MockRepository.Create<IReadOnlySettingCollection>();
        mockCatalog
            .Setup(x => x.Select(mockSettings.Object, It.IsAny<IEnumerable<string>>()))
            .Returns(TestLocales.Xx)
            .Verifiable();
        var mockProvider = MockRepository.Create<IReadOnlySettingCollectionProvider>();
        mockProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        mockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var defaultConnection = CreateConnection(passwordResetEnabled: false, name: "default");
        var chosen = CreateConnection(name: "two");
        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections
                {
                    Offered = [defaultConnection, CreateConnection(name: "one"), chosen],
                    Preselected = defaultConnection,
                }
            )
            .Verifiable();

        var mockResetter = MockRepository.Create<IInteractivePasswordResetter>();
        mockResetter
            .Setup(x =>
                x.SendResetCodeAsync(
                    mockContext.Object,
                    chosen,
                    "alice",
                    It.IsAny<InteractiveLocale>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync("flow-2")
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            passwordResetter: mockResetter.Object,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.PostForgotPasswordAsync(
            httpContext,
            "alice",
            connection: "two",
            returnUrl: null,
            uiLocales: null
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal("/acme/account/password/reset?flow=flow-2", redirect.Url);
    }

    [Fact]
    public async Task PostForgotPasswordAsync_WhenTheSelectedConnectionDisablesReset_IsNotFound()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var connection = CreateConnection(passwordResetEnabled: false);
        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections
                {
                    Offered = [connection, CreateConnection(name: "other")],
                    Preselected = connection,
                }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);

        var result = await handler.PostForgotPasswordAsync(
            httpContext,
            "alice",
            connection: "local",
            returnUrl: null,
            uiLocales: null
        );

        Assert.IsType<NotFound>(result);
    }

    #endregion

    #region GetForgotPasswordPageAsync Tests

    [Fact]
    public async Task GetForgotPasswordPageAsync_WhenNoOfferedConnectionEnablesReset_IsNotFound()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var connection = CreateConnection(passwordResetEnabled: false);
        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections { Offered = [connection], Preselected = connection }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);

        var result = await handler.GetForgotPasswordPageAsync(httpContext);

        Assert.IsType<NotFound>(result);
    }

    #endregion

    #region SelectResettableConnection Tests

    [Fact]
    public void SelectResettableConnection_WhenTheRequestNamesTheConnectionInAnotherCase_ReturnsItsStoredName()
    {
        var on = CreateConnection(passwordResetEnabled: true);

        var selected = InteractiveAuthenticationEndpointHandler.SelectResettableConnection(
            [on],
            "LOCAL",
            null
        );

        Assert.Equal("local", selected);
    }

    [Fact]
    public void SelectResettableConnection_WhenOnlyThePreselectedNameMatchesInAnotherCase_ReturnsItsStoredName()
    {
        var on = CreateConnection(passwordResetEnabled: true);

        var selected = InteractiveAuthenticationEndpointHandler.SelectResettableConnection(
            [on],
            "other",
            "Local"
        );

        Assert.Equal("local", selected);
    }

    [Fact]
    public void SelectResettableConnection_WhenNothingMatches_ReturnsNull()
    {
        var on = CreateConnection(passwordResetEnabled: true);

        var selected = InteractiveAuthenticationEndpointHandler.SelectResettableConnection(
            [on],
            "other",
            null
        );

        Assert.Null(selected);
    }

    #endregion

    #region GetForgotPasswordHref Tests

    [Fact]
    public void GetForgotPasswordHref_WhenOnlyANonPreselectedConnectionEnablesReset_ShowsTheLinkWithoutAName()
    {
        var off = CreateConnection(passwordResetEnabled: false, name: "off");
        var on = CreateConnection(passwordResetEnabled: true, name: "on");

        var href = InteractiveAuthenticationEndpointHandler.GetForgotPasswordHref(
            new SignInConnections { Offered = [off, on], Preselected = off },
            "",
            null
        );

        Assert.NotNull(href);
        Assert.DoesNotContain("connection=", href);
    }

    [Fact]
    public void GetForgotPasswordHref_WhenEveryOfferedConnectionDisablesReset_HidesTheLink()
    {
        var first = CreateConnection(passwordResetEnabled: false);
        var second = CreateConnection(passwordResetEnabled: false);

        var href = InteractiveAuthenticationEndpointHandler.GetForgotPasswordHref(
            new SignInConnections { Offered = [first, second], Preselected = null },
            "",
            null
        );

        Assert.Null(href);
    }

    [Fact]
    public void GetForgotPasswordHref_WhenThePreselectedConnectionEnablesReset_CarriesItsName()
    {
        var on = CreateConnection(passwordResetEnabled: true);

        var href = InteractiveAuthenticationEndpointHandler.GetForgotPasswordHref(
            new SignInConnections { Offered = [on], Preselected = on },
            "",
            null
        );

        Assert.NotNull(href);
        Assert.Contains("connection=local", href);
    }

    [Fact]
    public void GetForgotPasswordHref_WhenThePreselectedConnectionIsNotTheFirstResettable_CarriesItsStoredName()
    {
        var first = CreateConnection(passwordResetEnabled: true, name: "first");
        var preselected = CreateConnection(passwordResetEnabled: true, name: "Second");

        var href = InteractiveAuthenticationEndpointHandler.GetForgotPasswordHref(
            new SignInConnections { Offered = [first, preselected], Preselected = preselected },
            "",
            null
        );

        Assert.NotNull(href);
        Assert.Contains("connection=Second", href);
    }

    #endregion

    #region GetEmailPageAsync Tests

    [Fact]
    public async Task GetEmailPageAsync_WhenThePrincipalsConnectionDisablesVerification_IsNotFound()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Sid, "session-1"),
                    new Claim(ConnectionClaimTypes.Connection, "connection-1"),
                ],
                authenticationType: "cookie"
            )
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.AuthenticateAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName
                )
            )
            .ReturnsAsync(
                AuthenticateResult.Success(
                    new AuthenticationTicket(
                        principal,
                        InteractiveAuthenticationDefaults.CookieSchemeName
                    )
                )
            )
            .Verifiable();

        var mockSessionService = MockRepository.Create<ISessionService>();
        mockSessionService
            .Setup(x =>
                x.ValidateAndTouchAsync(
                    mockContext.Object,
                    "session-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true)
            .Verifiable();

        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        mockConnectionResolver
            .Setup(x =>
                x.GetByIdOrDefaultAsync(
                    mockContext.Object,
                    "connection-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(CreateConnection(emailVerificationEnabled: false))
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            sessionService: mockSessionService.Object
        );

        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        httpContext.Features.Set(mockFeature.Object);

        var result = await handler.GetEmailPageAsync(httpContext);

        Assert.IsType<NotFound>(result);
    }

    [Fact]
    public async Task GetEmailPageAsync_WhenThePrincipalsConnectionDoesNotResolve_IsNotFound()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Sid, "session-1"),
                    new Claim(ConnectionClaimTypes.Connection, "connection-1"),
                ],
                authenticationType: "cookie"
            )
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.AuthenticateAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName
                )
            )
            .ReturnsAsync(
                AuthenticateResult.Success(
                    new AuthenticationTicket(
                        principal,
                        InteractiveAuthenticationDefaults.CookieSchemeName
                    )
                )
            )
            .Verifiable();

        var mockSessionService = MockRepository.Create<ISessionService>();
        mockSessionService
            .Setup(x =>
                x.ValidateAndTouchAsync(
                    mockContext.Object,
                    "session-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true)
            .Verifiable();

        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        mockConnectionResolver
            .Setup(x =>
                x.GetByIdOrDefaultAsync(
                    mockContext.Object,
                    "connection-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((ResolvedConnection?)null)
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            sessionService: mockSessionService.Object
        );

        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        httpContext.Features.Set(mockFeature.Object);

        var result = await handler.GetEmailPageAsync(httpContext);

        Assert.IsType<NotFound>(result);
    }

    #endregion

    #region PostSendEmailCodeAsync Tests

    [Fact]
    public async Task PostSendEmailCodeAsync_WhenTheFormCarriesALanguageTag_MailsInThatLocale()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx, TestLocales.Yy]).Verifiable();
        IUiLocale? carried = TestLocales.Yy;
        mockCatalog.Setup(x => x.TryGet("yy", out carried)).Returns(true).Verifiable();

        var mockSettings = MockRepository.Create<IReadOnlySettingCollection>();
        // The page the end user saw was yy, so the mail is worded in yy, although the browser prefers xx.
        mockCatalog
            .Setup(x =>
                x.Select(
                    mockSettings.Object,
                    It.Is<IEnumerable<string>>(preferences =>
                        preferences.SequenceEqual(new[] { "yy", "xx" }, StringComparer.Ordinal)
                    )
                )
            )
            .Returns(TestLocales.Yy)
            .Verifiable();

        var mockProvider = MockRepository.Create<IReadOnlySettingCollectionProvider>();
        mockProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        mockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Sid, "session-1"),
                    new Claim(ConnectionClaimTypes.Connection, "connection-1"),
                ],
                authenticationType: "cookie"
            )
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.AuthenticateAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName
                )
            )
            .ReturnsAsync(
                AuthenticateResult.Success(
                    new AuthenticationTicket(
                        principal,
                        InteractiveAuthenticationDefaults.CookieSchemeName
                    )
                )
            )
            .Verifiable();

        var mockSessionService = MockRepository.Create<ISessionService>();
        mockSessionService
            .Setup(x =>
                x.ValidateAndTouchAsync(
                    mockContext.Object,
                    "session-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true)
            .Verifiable();

        var mockVerifier = MockRepository.Create<IInteractiveEmailVerifier>();
        mockVerifier
            .Setup(x =>
                x.SendVerificationCodeAsync(
                    mockContext.Object,
                    principal,
                    TestLocales.Yy,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(InteractiveEmailCodeResult.Sent("flow-1"))
            .Verifiable();

        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        mockConnectionResolver
            .Setup(x =>
                x.GetByIdOrDefaultAsync(
                    mockContext.Object,
                    "connection-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(CreateConnection())
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            emailVerifier: mockVerifier.Object,
            sessionService: mockSessionService.Object
        );

        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";
        httpContext.Request.Headers.AcceptLanguage = "xx";

        var result = await handler.PostSendEmailCodeAsync(httpContext, uiLocales: "yy");

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal("/acme/account/email?flow=flow-1&ui_locales=yy", redirect.Url);
    }

    #endregion

    #region PostVerifyEmailAsync Tests

    [Fact]
    public async Task PostVerifyEmailAsync_WhenTheFormCarriesALanguageTag_KeepsItInTheRedirect()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx, TestLocales.Yy]).Verifiable();
        IUiLocale? carried = TestLocales.Yy;
        mockCatalog.Setup(x => x.TryGet("yy", out carried)).Returns(true).Verifiable();

        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Sid, "session-1"),
                    new Claim(ConnectionClaimTypes.Connection, "connection-1"),
                ],
                authenticationType: "cookie"
            )
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.AuthenticateAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName
                )
            )
            .ReturnsAsync(
                AuthenticateResult.Success(
                    new AuthenticationTicket(
                        principal,
                        InteractiveAuthenticationDefaults.CookieSchemeName
                    )
                )
            )
            .Verifiable();

        var mockSessionService = MockRepository.Create<ISessionService>();
        mockSessionService
            .Setup(x =>
                x.ValidateAndTouchAsync(
                    mockContext.Object,
                    "session-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true)
            .Verifiable();

        var mockVerifier = MockRepository.Create<IInteractiveEmailVerifier>();
        mockVerifier
            .Setup(x =>
                x.VerifyEmailAsync(
                    mockContext.Object,
                    principal,
                    "flow-1",
                    It.Is<Secret<char>>(s => SecretArguments.Reveals(s, "000000")),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(InteractiveEmailCodeResult.Refused("invalid_code"))
            .Verifiable();

        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        mockConnectionResolver
            .Setup(x =>
                x.GetByIdOrDefaultAsync(
                    mockContext.Object,
                    "connection-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(CreateConnection())
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            emailVerifier: mockVerifier.Object,
            sessionService: mockSessionService.Object
        );

        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.PostVerifyEmailAsync(
            httpContext,
            flow: "flow-1",
            code: "000000",
            uiLocales: "yy"
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal(
            "/acme/account/email?flow=flow-1&error=invalid_code&ui_locales=yy",
            redirect.Url
        );
    }

    #endregion

    #region DescribeLoginError Tests

    [Fact]
    public void DescribeLoginError_WhenTooManyCodes_ReturnsTheTooManyCodesMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribeLoginError(
            InteractiveEmailCodeErrors.TooManyCodes,
            messages
        );

        Assert.Equal(messages.TooManyCodesError, result);
    }

    [Fact]
    public void DescribeLoginError_WhenNoConnectionIsChosen_ReturnsTheConnectionRequiredMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribeLoginError(
            InteractiveAuthenticationEndpointHandler.ConnectionRequiredCode,
            messages
        );

        Assert.Equal(messages.ConnectionRequiredError, result);
    }

    [Fact]
    public void DescribeLoginError_WhenTheConnectionIsNotAvailable_ReturnsTheConnectionUnavailableMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribeLoginError(
            InteractiveAuthenticationEndpointHandler.ConnectionUnavailableCode,
            messages
        );

        Assert.Equal(messages.ConnectionUnavailableError, result);
    }

    #endregion

    #region PostLoginAsync Tests

    // The strict mocks refuse every call a sign-in makes once its principal is normalized, so nothing follows.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task PostLoginAsync_WhenTheVerifiedPrincipalNamesNoSubject_Throws(string? subject)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity("test"));
        var connection = CreateConnection();
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.Setup(x => x.GetSubjectId(principal)).Returns(subject).Verifiable();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x =>
                x.SelectAsync(mockContext.Object, "/", "local", It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new ConnectionSelection { Connection = connection })
            .Verifiable();

        var mockVerifier = MockRepository.Create<IInteractiveCredentialVerifier>();
        mockVerifier
            .Setup(x =>
                x.VerifyCredentialAsync(
                    mockContext.Object,
                    connection,
                    "alice",
                    It.IsAny<Secret<char>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(principal)
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            MockRepository.Create<ITenantResolver>().Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object,
            credentialVerifier: mockVerifier.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await handler.PostLoginAsync(
                httpContext,
                "alice",
                "secret",
                connection: "local",
                returnUrl: null,
                uiLocales: null
            )
        );

        Assert.Equal(
            "The credential verifier answered a principal that names no subject, so nobody is signed in.",
            exception.Message
        );
    }

    [Fact]
    public async Task PostLoginAsync_WhenNoConnectionIsPosted_RedirectsBackWithConnectionRequired()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.SelectAsync(mockContext.Object, "/", "", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ConnectionSelection
                {
                    ErrorCode = ConnectionSelectionErrors.Required,
                    ErrorDescription = "No connection is available.",
                }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.PostLoginAsync(
            httpContext,
            "alice",
            "secret",
            connection: "",
            returnUrl: null,
            uiLocales: null
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=connection_required", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_WhenAnUnofferedConnectionIsPosted_RedirectsBackWithConnectionUnavailable()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x =>
                x.SelectAsync(mockContext.Object, "/", "other", It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new ConnectionSelection
                {
                    ErrorCode = ConnectionSelectionErrors.Unavailable,
                    ErrorDescription = "The connection is not offered.",
                }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.PostLoginAsync(
            httpContext,
            "alice",
            "secret",
            connection: "other",
            returnUrl: null,
            uiLocales: null
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=connection_unavailable", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_WhenNoConnectionIsOffered_RedirectsBackWithConnectionUnavailable()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.SelectAsync(mockContext.Object, "/", "", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ConnectionSelection
                {
                    ErrorCode = ConnectionSelectionErrors.Unavailable,
                    ErrorDescription = "The connection is not offered.",
                }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object
        );

        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.PostLoginAsync(
            httpContext,
            "alice",
            "secret",
            connection: "",
            returnUrl: null,
            uiLocales: null
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=connection_unavailable", redirect.Url, StringComparison.Ordinal);
    }

    #endregion

    #region PostLoginAsync Second Factor Tests

    [Fact]
    public async Task PostLoginAsync_AccountHoldingAnAuthenticator_BeginsItsKind()
    {
        var authenticator = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            raises: true,
            state: InteractiveSecondFactorState.Create(holdsCredential: true, canComplete: true),
            beginResult: InteractiveSecondFactorBeginResult.Accepted("flow-9", isDelivered: false)
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.PendingSignInSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.Is<AuthenticationProperties?>(properties =>
                        properties != null
                        && properties.Items["second_factor_kind"] == SecondFactorKinds.Totp
                        && properties.Items["second_factor_flow"] == "flow-9"
                        && properties.Items["second_factor_delivered"] == "false"
                        && properties.Items["second_factor_kinds"] == SecondFactorKinds.Totp
                    )
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(),
            [authenticator.Object],
            mockAuthentication,
            selectsLocale: true,
            redirects: true,
            refuses: false,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login/code", redirect.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("status=sent", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_MfaRequiredWithoutAnAuthenticator_RefusesAccessDenied()
    {
        var authenticator = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            state: InteractiveSecondFactorState.Create(holdsCredential: false, canComplete: false),
            readsKind: false
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(mfaRequired: true),
            [authenticator.Object],
            mockAuthentication,
            selectsLocale: false,
            redirects: true,
            refuses: true,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=access_denied", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_AuthenticatorThatCannotComplete_RefusesAccessDenied()
    {
        var authenticator = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            raises: true,
            state: InteractiveSecondFactorState.Create(holdsCredential: true, canComplete: false),
            readsKind: false
        );

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(),
            [authenticator.Object],
            MockRepository.Create<IAuthenticationService>(),
            selectsLocale: false,
            redirects: true,
            refuses: true,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=access_denied", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_EmailMfaRequired_BeginsTheMailedCode()
    {
        var emailCode = CreateFactor(
            SecondFactorKinds.EmailCode,
            isStandalone: false,
            raises: false,
            state: InteractiveSecondFactorState.Create(holdsCredential: false, canComplete: true),
            beginResult: InteractiveSecondFactorBeginResult.Accepted("flow-9", isDelivered: true)
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.PendingSignInSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.Is<AuthenticationProperties?>(properties =>
                        properties != null
                        && properties.Items["second_factor_kind"] == SecondFactorKinds.EmailCode
                    )
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(mfaRequired: false, emailMfaRequired: true),
            [emailCode.Object],
            mockAuthentication,
            selectsLocale: true,
            redirects: true,
            refuses: false,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login/code", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_EmailMfaRequiredWithoutAnAddress_RefusesAccessDenied()
    {
        var emailCode = CreateFactor(
            SecondFactorKinds.EmailCode,
            isStandalone: false,
            raises: false,
            state: InteractiveSecondFactorState.Create(holdsCredential: false, canComplete: false),
            readsKind: false
        );

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(mfaRequired: false, emailMfaRequired: true),
            [emailCode.Object],
            MockRepository.Create<IAuthenticationService>(),
            selectsLocale: false,
            redirects: true,
            refuses: true,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=access_denied", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_TwoKindsCanComplete_RedirectsToTheChooser()
    {
        var authenticator = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            raises: true,
            state: InteractiveSecondFactorState.Create(holdsCredential: true, canComplete: true)
        );
        var passkey = CreateFactor(
            SecondFactorKinds.Passkey,
            isStandalone: true,
            raises: true,
            state: InteractiveSecondFactorState.Create(holdsCredential: true, canComplete: true)
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.PendingSignInSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.Is<AuthenticationProperties?>(properties =>
                        properties != null
                        && !properties.Items.ContainsKey("second_factor_flow")
                        && properties.Items["second_factor_kinds"] == "totp passkey"
                    )
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(),
            [authenticator.Object, passkey.Object],
            mockAuthentication,
            selectsLocale: false,
            redirects: true,
            refuses: false,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login/second-factor", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_NoRequirementAndNoAuthenticator_CompletesWithThePassword()
    {
        var authenticator = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            state: InteractiveSecondFactorState.Create(holdsCredential: false, canComplete: false),
            readsKind: false
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<AuthenticationProperties?>()
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(mfaRequired: false, emailMfaRequired: false),
            [authenticator.Object],
            mockAuthentication,
            selectsLocale: false,
            redirects: false,
            refuses: false,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal("/", redirect.Url);
    }

    [Fact]
    public async Task PostLoginAsync_NothingRequiredAndNoAuthenticator_DoesNotReadTheMailedFactorsState()
    {
        var authenticator = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            state: InteractiveSecondFactorState.Create(holdsCredential: false, canComplete: false),
            readsKind: false
        );
        var mockMailed = MockRepository.Create<IInteractiveSecondFactor>();
        mockMailed.SetupGet(x => x.IsStandalone).Returns(false).Verifiable();
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<AuthenticationProperties?>()
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(mfaRequired: false, emailMfaRequired: false),
            [authenticator.Object, mockMailed.Object],
            mockAuthentication,
            selectsLocale: false,
            redirects: false,
            refuses: false,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal("/", redirect.Url);
    }

    #endregion

    #region DescribeSignInCodeError Tests

    [Fact]
    public void DescribeSignInCodeError_WhenTheAccountHasNoEmail_ReturnsTheNoEmailMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribeSignInCodeError(
            InteractiveEmailCodeErrors.NoEmail,
            messages
        );

        Assert.Equal(messages.NoEmailError, result);
    }

    [Fact]
    public void DescribeSignInCodeError_ForAnUnknownCode_ReturnsTheGenericMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribeSignInCodeError(
            "boom",
            messages
        );

        Assert.Equal(messages.EmailCodeFailedError, result);
    }

    [Fact]
    public void DescribeSignInCodeError_ForAnEmptyField_ReturnsTheMissingFieldsMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribeSignInCodeError(
            InteractivePasswordChangeErrors.InvalidRequest,
            messages
        );

        Assert.Equal(messages.MissingFieldsError, result);
    }

    #endregion

    #region DescribePasswordResetError Tests

    [Fact]
    public void DescribePasswordResetError_ForAnUnknownCode_ReturnsTheRefusedPasswordMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribePasswordResetError(
            "password_too_short",
            messages
        );

        Assert.Equal(messages.PasswordRefusedError, result);
    }

    [Fact]
    public void DescribePasswordResetError_WhenNoConnectionIsChosen_ReturnsTheConnectionRequiredMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribePasswordResetError(
            InteractiveAuthenticationEndpointHandler.ConnectionRequiredCode,
            messages
        );

        Assert.Equal(messages.ConnectionRequiredError, result);
    }

    [Fact]
    public void DescribePasswordResetError_WhenTheConnectionIsNotAvailable_ReturnsTheConnectionUnavailableMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribePasswordResetError(
            InteractiveAuthenticationEndpointHandler.ConnectionUnavailableCode,
            messages
        );

        Assert.Equal(messages.ConnectionUnavailableError, result);
    }

    [Fact]
    public void DescribePasswordResetError_ForAnEmptyField_ReturnsTheMissingFieldsMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribePasswordResetError(
            InteractivePasswordChangeErrors.InvalidRequest,
            messages
        );

        Assert.Equal(messages.MissingFieldsError, result);
    }

    [Fact]
    public void DescribePasswordResetError_ForAResetTheBackendDoesNotSupport_ReturnsTheGenericMessage()
    {
        var messages = TestLocales.Xx.Messages;

        var result = InteractiveAuthenticationEndpointHandler.DescribePasswordResetError(
            InteractivePasswordChangeErrors.NotSupported,
            messages
        );

        Assert.Equal(messages.EmailCodeFailedError, result);
    }

    #endregion

    #region CreatePendingSignInProperties Tests

    [Fact]
    public void CreatePendingSignInProperties_WhenRenewingAPendingSignIn_KeepsItsIssueAndExpiryTimes()
    {
        var issued = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        var expires = issued.AddMinutes(15);
        var pending = new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = expires };

        var renewed = InteractiveAuthenticationEndpointHandler.CreatePendingSignInProperties(
            "email_code",
            "flow-2",
            true,
            ["email_code", "totp"],
            "/foo",
            "yy",
            pending
        );

        Assert.Equal(issued, renewed.IssuedUtc);
        Assert.Equal(expires, renewed.ExpiresUtc);
        Assert.Equal("email_code", renewed.Items["second_factor_kind"]);
        Assert.Equal("flow-2", renewed.Items["second_factor_flow"]);
        Assert.Equal("true", renewed.Items["second_factor_delivered"]);
        Assert.Equal("email_code totp", renewed.Items["second_factor_kinds"]);
    }

    [Fact]
    public void CreatePendingSignInProperties_ForANewPendingSignIn_LeavesTheTimesToTheCookie()
    {
        var properties = InteractiveAuthenticationEndpointHandler.CreatePendingSignInProperties(
            "email_code",
            "flow-1",
            false,
            ["email_code"],
            "/foo",
            "yy",
            pending: null
        );

        Assert.Null(properties.IssuedUtc);
        Assert.Null(properties.ExpiresUtc);
    }

    #endregion

    #region PostSignInCodeAsync Tests

    [Fact]
    public async Task PostSignInCodeAsync_RaisingKindAccepted_AddsItsMethodsAndResolvesTheAcrAgain()
    {
        var connection = CreateConnection();
        var totp = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        SetupComplete(totp, InteractiveSecondFactorCompleteResult.Accepted(["otp", "mfa"]));
        var mockLimiter = MockRepository.Create<IPasswordAttemptLimiter>();
        mockLimiter
            .Setup(x =>
                x.IsLimitReachedAsync(
                    It.IsAny<OpenIdContext>(),
                    connection,
                    AttemptKey,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(false)
            .Verifiable();
        mockLimiter
            .Setup(x =>
                x.RecordFailureAsync(
                    It.IsAny<OpenIdContext>(),
                    connection,
                    AttemptKey,
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var mockEffects = MockRepository.Create<IPostCommitSecurityEffects>();
        mockEffects
            .Setup(x => x.ResetPasswordAttemptsAsync("acme", "connection-1", AttemptKey))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());
        var mockAcr = MockRepository.Create<IAuthenticationContextReferenceResolver>();
        mockAcr
            .Setup(x =>
                x.ResolveAsync(
                    It.Is<AuthenticationContextReferenceRequest>(request =>
                        request.AuthenticationMethods.SequenceEqual(new[] { "pwd", "otp", "mfa" })
                        && request.IdentityProvider == "local"
                        && ReferenceEquals(request.Settings, connection.Settings)
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync("urn:acr:mfa")
            .Verifiable();
        ClaimsPrincipal? signedIn = null;
        var mockAuthentication = SetupPendingAuthentication(totp.Object.Kind, delivered: true);
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<AuthenticationProperties?>()
                )
            )
            .Callback<HttpContext, string?, ClaimsPrincipal, AuthenticationProperties?>(
                (_, _, principal, _) => signedIn = principal
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostSignInCodeAsync(
            connection,
            totp,
            mockLimiter.Object,
            mockAcr.Object,
            mockAuthentication,
            "000000",
            mockEffects.Object,
            completes: true,
            cancellationToken: CancellationToken.None
        );

        Assert.IsType<RedirectHttpResult>(result);
        Assert.NotNull(signedIn);
        Assert.Equal("urn:acr:mfa", signedIn.FindFirst(JoseClaimNames.Payload.Acr)?.Value);
        Assert.Equal(
            ["pwd", "otp", "mfa"],
            signedIn.FindAll(JoseClaimNames.Payload.Amr).Select(claim => claim.Value)
        );
    }

    [Fact]
    public async Task PostSignInCodeAsync_EmailCodeAccepted_KeepsTheAcr()
    {
        var connection = CreateConnection();
        var emailCode = CreateFactor(
            SecondFactorKinds.EmailCode,
            isStandalone: false,
            raises: false
        );
        SetupComplete(emailCode, InteractiveSecondFactorCompleteResult.Accepted(["otp", "mfa"]));
        ClaimsPrincipal? signedIn = null;
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.EmailCode,
            delivered: true
        );
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<AuthenticationProperties?>()
                )
            )
            .Callback<HttpContext, string?, ClaimsPrincipal, AuthenticationProperties?>(
                (_, _, principal, _) => signedIn = principal
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostSignInCodeAsync(
            connection,
            emailCode,
            MockRepository.Create<IPasswordAttemptLimiter>().Object,
            MockRepository.Create<IAuthenticationContextReferenceResolver>().Object,
            mockAuthentication,
            "123456",
            null,
            completes: true,
            cancellationToken: CancellationToken.None
        );

        Assert.IsType<RedirectHttpResult>(result);
        Assert.NotNull(signedIn);
        Assert.Equal("urn:acr:first", signedIn.FindFirst(JoseClaimNames.Payload.Acr)?.Value);
        Assert.Contains(
            signedIn.Claims,
            claim => claim.Type == JoseClaimNames.Payload.Amr && claim.Value == "mfa"
        );
    }

    [Fact]
    public async Task PostSignInCodeAsync_TheProofCannotBeRecorded_SignsInAndLogsIt()
    {
        var connection = CreateConnection();
        var emailCode = CreateFactor(
            SecondFactorKinds.EmailCode,
            isStandalone: false,
            raises: false
        );
        SetupComplete(emailCode, InteractiveSecondFactorCompleteResult.Accepted(["otp", "mfa"]));
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.EmailCode,
            delivered: true
        );
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<AuthenticationProperties?>()
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostSignInCodeAsync(
            connection,
            emailCode,
            MockRepository.Create<IPasswordAttemptLimiter>().Object,
            MockRepository.Create<IAuthenticationContextReferenceResolver>().Object,
            mockAuthentication,
            "123456",
            null,
            completes: true,
            proofFailure: new InvalidOperationException("The coordination store is down."),
            cancellationToken: CancellationToken.None
        );

        Assert.IsType<RedirectHttpResult>(result);
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(41001, record.Id.Id);
        Assert.Equal(LogLevel.Error, record.Level);
        Logger.Collector.Clear();
    }

    [Fact]
    public async Task PostSignInCodeAsync_AttemptLimitReached_EndsThePendingSignIn()
    {
        var connection = CreateConnection();
        var totp = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        var mockLimiter = MockRepository.Create<IPasswordAttemptLimiter>();
        mockLimiter
            .Setup(x =>
                x.IsLimitReachedAsync(
                    It.IsAny<OpenIdContext>(),
                    connection,
                    AttemptKey,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true)
            .Verifiable();
        var mockAuthentication = SetupPendingAuthentication(totp.Object.Kind, delivered: true);

        var result = await PostSignInCodeAsync(
            connection,
            totp,
            mockLimiter.Object,
            MockRepository.Create<IAuthenticationContextReferenceResolver>().Object,
            mockAuthentication,
            "000000",
            null,
            completes: false,
            cancellationToken: CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=too_many_attempts", redirect.Url, StringComparison.Ordinal);
        Assert.Contains("/account/login", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostSignInCodeAsync_RaisingKindRefused_CountsTheAttempt()
    {
        var connection = CreateConnection();
        var totp = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        SetupComplete(totp, InteractiveSecondFactorCompleteResult.Refused("invalid_code"));
        var mockLimiter = MockRepository.Create<IPasswordAttemptLimiter>();
        mockLimiter
            .Setup(x =>
                x.IsLimitReachedAsync(
                    It.IsAny<OpenIdContext>(),
                    connection,
                    AttemptKey,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(false)
            .Verifiable();
        mockLimiter
            .Setup(x =>
                x.RecordFailureAsync(
                    It.IsAny<OpenIdContext>(),
                    connection,
                    AttemptKey,
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var mockAuthentication = SetupPendingAuthentication(
            totp.Object.Kind,
            delivered: true,
            signsOut: false
        );

        var result = await PostSignInCodeAsync(
            connection,
            totp,
            mockLimiter.Object,
            MockRepository.Create<IAuthenticationContextReferenceResolver>().Object,
            mockAuthentication,
            "000000",
            null,
            completes: false,
            cancellationToken: CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=invalid_code", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostSignInCodeAsync_PrincipalWithoutASubject_EndsThePendingSignIn()
    {
        var connection = CreateConnection();
        var totp = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        var mockAuthentication = SetupPendingAuthentication(totp.Object.Kind, delivered: true);

        var result = await PostSignInCodeAsync(
            connection,
            totp,
            MockRepository.Create<IPasswordAttemptLimiter>().Object,
            MockRepository.Create<IAuthenticationContextReferenceResolver>().Object,
            mockAuthentication,
            "000000",
            null,
            completes: false,
            subjectId: null,
            cancellationToken: CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login", redirect.Url, StringComparison.Ordinal);
    }

    #endregion

    #region GetLoginPageAsync Tests

    [Fact]
    public async Task GetLoginPageAsync_WhenTheRequestCarriesAnError_ShowsThePageWithTheErrorAndTheRedirectButtons()
    {
        var strategy = MockRepository.Create<IRedirectConnectionStrategy>();
        var connection = CreateRedirectConnection(strategy.Object, "corp", "Corp");
        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x =>
                x.GetOfferedAsync(It.IsAny<OpenIdContext>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new SignInConnections
                {
                    Offered = [],
                    Redirect = [connection],
                    RequestedRedirect = connection,
                }
            )
            .Verifiable();
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        var catalog = new DefaultInteractiveSecondFactorCatalog([]);

        var result = await GetPageAsync(
            (handler, httpContext) => handler.GetLoginPageAsync(httpContext),
            mockAuthentication,
            catalog,
            rendersPage: true,
            signInConnectionService: mockConnections.Object,
            queryString: "?error=connection_failed"
        );

        var html = await ReadHtmlAsync(result);
        Assert.Contains("Xx connection failed", html, StringComparison.Ordinal);
        Assert.Contains(
            "<button id=\"connection-corp\" type=\"submit\">Corp</button>",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task GetLoginPageAsync_WhenTheParkedRequestNamesARedirectConnection_BeginsIt()
    {
        const string providerUri = "https://idp.example/authorize?state=abc";
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        mockTenant.SetupGet(x => x.TenantId).Returns("acme").Verifiable();
        mockTenant.SetupGet(x => x.Issuer).Returns("https://acme.auth.test/").Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var start = new RedirectSignInStart
        {
            RedirectUri = providerUri,
            KeptState = JsonElement.Parse("{}"),
        };
        var strategy = MockRepository.Create<IRedirectConnectionStrategy>();
        strategy
            .Setup(x =>
                x.BeginAsync(It.IsAny<RedirectSignInBeginContext>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(start)
            .Verifiable();
        var connection = CreateRedirectConnection(strategy.Object, "corp", "Corp");
        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections
                {
                    Offered = [],
                    Redirect = [connection],
                    RequestedRedirect = connection,
                }
            )
            .Verifiable();
        var mockRecords = MockRepository.Create<NCode.Coordination.IRecordService>();
        var coordinationOptions = new NCode.Coordination.CoordinationHostOptions
        {
            Cluster = "test",
        };
        var hostOptions = Options.Create(coordinationOptions);
        var mockTransactions = MockRepository.Create<RedirectSignInTransactions>(
            mockRecords.Object,
            hostOptions,
            TimeProvider.System
        );
        mockTransactions
            .Setup(x =>
                x.StoreAsync(
                    "acme",
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<RedirectSignInTransaction>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();
        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object,
            redirectSignInTransactions: mockTransactions.Object
        );
        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.GetLoginPageAsync(httpContext);

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal(providerUri, redirect.Url);
    }

    [Fact]
    public async Task GetLoginPageAsync_WhenTheRequestedRedirectConnectionFailsToBegin_RedirectsBackWithConnectionFailed()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        mockTenant.SetupGet(x => x.Issuer).Returns("https://acme.auth.test/").Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var exception = new InvalidOperationException("The provider's metadata is unavailable.");
        var strategy = MockRepository.Create<IRedirectConnectionStrategy>();
        strategy
            .Setup(x =>
                x.BeginAsync(It.IsAny<RedirectSignInBeginContext>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(exception)
            .Verifiable();
        var connection = CreateRedirectConnection(strategy.Object, "corp", "Corp");
        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.GetOfferedAsync(mockContext.Object, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new SignInConnections
                {
                    Offered = [],
                    Redirect = [connection],
                    RequestedRedirect = connection,
                }
            )
            .Verifiable();

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();
        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var logger = new FakeLogger<InteractiveAuthenticationEndpointHandler>();
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object,
            logger: logger
        );
        var httpContext = new DefaultHttpContext { RequestServices = serviceProvider };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        var result = await handler.GetLoginPageAsync(httpContext);

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=connection_failed", redirect.Url, StringComparison.Ordinal);
        var records = logger.Collector.GetSnapshot();
        // Event 41007 is RedirectSignInBeginFailed.
        var record = Assert.Single(records, candidate => candidate.Id.Id == 41007);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Same(exception, record.Exception);
        Assert.DoesNotContain(records, candidate => candidate.Id.Id == 41003);
    }

    #endregion

    #region GetSecondFactorChooserPageAsync Tests

    [Fact]
    public async Task GetSecondFactorChooserPageAsync_NoPendingSignIn_RedirectsToTheLoginPage()
    {
        var factor = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);
        var mockAuthentication = SetupNoPendingAuthentication();

        var result = await GetPageAsync(
            (handler, httpContext) => handler.GetSecondFactorChooserPageAsync(httpContext),
            mockAuthentication,
            catalog
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetSecondFactorChooserPageAsync_NoOfferedKindIsRegistered_RedirectsToTheLoginPage()
    {
        var factor = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Passkey,
            delivered: false,
            signsOut: false
        );

        var result = await GetPageAsync(
            (handler, httpContext) => handler.GetSecondFactorChooserPageAsync(httpContext),
            mockAuthentication,
            catalog
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetSecondFactorChooserPageAsync_TwoKinds_ListsEachDisplayName()
    {
        var first = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        first
            .Setup(x => x.GetDisplayName(It.IsAny<InteractiveLocale>()))
            .Returns("Kind one")
            .Verifiable();
        first.SetupGet(x => x.Order).Returns(1).Verifiable();
        first.SetupGet(x => x.RequiresScript).Returns(false).Verifiable();
        var second = CreateFactor(SecondFactorKinds.Passkey, isStandalone: true, raises: true);
        second
            .Setup(x => x.GetDisplayName(It.IsAny<InteractiveLocale>()))
            .Returns("Kind two")
            .Verifiable();
        second.SetupGet(x => x.Order).Returns(2).Verifiable();
        second.SetupGet(x => x.RequiresScript).Returns(false).Verifiable();
        var catalog = new DefaultInteractiveSecondFactorCatalog([first.Object, second.Object]);
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Totp,
            delivered: false,
            signsOut: false,
            offeredKinds: [SecondFactorKinds.Totp, SecondFactorKinds.Passkey]
        );

        var result = await GetPageAsync(
            (handler, httpContext) => handler.GetSecondFactorChooserPageAsync(httpContext),
            mockAuthentication,
            catalog,
            rendersPage: true
        );

        var html = await ReadHtmlAsync(result);
        Assert.Contains(">Kind one</button>", html, StringComparison.Ordinal);
        Assert.Contains(">Kind two</button>", html, StringComparison.Ordinal);
    }

    #endregion

    #region GetSignInCodePageAsync Tests

    [Fact]
    public async Task GetSignInCodePageAsync_NoFlow_RedirectsToTheChooser()
    {
        var factor = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Totp,
            delivered: false,
            signsOut: false,
            flowId: null
        );

        var result = await GetPageAsync(
            (handler, httpContext) => handler.GetSignInCodePageAsync(httpContext),
            mockAuthentication,
            catalog
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login/second-factor", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetSignInCodePageAsync_SeveralOfferedKinds_LinksTheChooser()
    {
        var factor = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        SetupScriptOptions(factor, requiresScript: false, scriptOptions: null);
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Totp,
            delivered: true,
            signsOut: false,
            offeredKinds: [SecondFactorKinds.Totp, SecondFactorKinds.Passkey]
        );

        var result = await GetPageAsync(
            (handler, httpContext) => handler.GetSignInCodePageAsync(httpContext),
            mockAuthentication,
            catalog,
            rendersPage: true,
            connection: CreateConnection()
        );

        var html = await ReadHtmlAsync(result);
        Assert.Contains("id=\"other-kinds\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetSignInCodePageAsync_PasskeyFlow_RendersItsOptions()
    {
        var factor = CreateFactor(SecondFactorKinds.Passkey, isStandalone: true, raises: true);
        SetupScriptOptions(factor, requiresScript: true, scriptOptions: "{\"challenge\":\"abc\"}");
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Passkey,
            delivered: false,
            signsOut: false
        );

        var result = await GetPageAsync(
            (handler, httpContext) => handler.GetSignInCodePageAsync(httpContext),
            mockAuthentication,
            catalog,
            rendersPage: true,
            connection: CreateConnection()
        );

        var html = await ReadHtmlAsync(result);
        Assert.Contains("data-second-factor-kind=\"passkey\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "data-webauthn-options=\"{&quot;challenge&quot;:&quot;abc&quot;}\"",
            html,
            StringComparison.Ordinal
        );
    }

    private static void SetupScriptOptions(
        Mock<IInteractiveSecondFactor> factor,
        bool requiresScript,
        string? scriptOptions
    )
    {
        // The handler reads the kind's need for a script only when the kind has no options.
        var setupRequiresScript = factor.SetupGet(x => x.RequiresScript).Returns(requiresScript);
        if (scriptOptions is null)
        {
            setupRequiresScript.Verifiable();
        }

        factor
            .Setup(x =>
                x.GetScriptOptionsOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ResolvedConnection>(),
                    It.IsAny<ClaimsPrincipal>(),
                    "flow-9",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(scriptOptions)
            .Verifiable();
    }

    #endregion

    #region PostSecondFactorChooserAsync Tests

    [Fact]
    public async Task PostSecondFactorChooserAsync_FactorRefused_EndsThePendingSignInAndRefuses()
    {
        var connection = CreateConnection();
        var refused = InteractiveSecondFactorBeginResult.Refused("account_unusable");
        var factor = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            raises: true,
            beginResult: refused
        );
        var mockAuthentication = SetupPendingAuthentication(factor.Object.Kind, delivered: false);

        var result = await PostSecondFactorChooserAsync(
            connection,
            factor,
            mockAuthentication,
            refuses: true,
            cancellationToken: CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=access_denied", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostSecondFactorChooserAsync_FactorAccepted_RedirectsToTheCodePageWithTheFlow()
    {
        var connection = CreateConnection();
        var accepted = InteractiveSecondFactorBeginResult.Accepted("flow-x", isDelivered: true);
        var factor = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            raises: true,
            beginResult: accepted
        );
        var mockAuthentication = SetupPendingAuthentication(
            factor.Object.Kind,
            delivered: false,
            signsOut: false
        );
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.PendingSignInSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.Is<AuthenticationProperties?>(properties =>
                        properties != null
                        && properties.Items["second_factor_kind"] == SecondFactorKinds.Totp
                        && properties.Items["second_factor_flow"] == "flow-x"
                        && properties.Items["second_factor_delivered"] == "true"
                    )
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostSecondFactorChooserAsync(
            connection,
            factor,
            mockAuthentication,
            refuses: false,
            cancellationToken: CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login/code", redirect.Url, StringComparison.Ordinal);
        Assert.Contains("status=sent", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostSecondFactorChooserAsync_TooManyCodes_EndsThePendingSignIn()
    {
        var connection = CreateConnection();
        var refused = InteractiveSecondFactorBeginResult.Refused(
            InteractiveEmailCodeErrors.TooManyCodes
        );
        var factor = CreateFactor(
            SecondFactorKinds.Totp,
            isStandalone: true,
            raises: true,
            beginResult: refused
        );
        var mockAuthentication = SetupPendingAuthentication(factor.Object.Kind, delivered: false);

        var result = await PostSecondFactorChooserAsync(
            connection,
            factor,
            mockAuthentication,
            refuses: false,
            cancellationToken: CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=too_many_codes", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostSecondFactorChooserAsync_KindNotOffered_EndsThePendingSignIn()
    {
        var connection = CreateConnection();
        var factor = CreateFactor(SecondFactorKinds.Passkey, isStandalone: true, raises: true);
        factor
            .Setup(x =>
                x.BeginAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ResolvedConnection>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<InteractiveLocale>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(InteractiveSecondFactorBeginResult.Refused("unused"))
            .Verifiable(Times.Never());
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Totp,
            delivered: false
        );

        var result = await PostSecondFactorChooserAsync(
            connection,
            factor,
            mockAuthentication,
            refuses: false,
            postedKind: SecondFactorKinds.Passkey,
            cancellationToken: CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostSecondFactorChooserAsync_UnknownKind_EndsThePendingSignIn()
    {
        var connection = CreateConnection();
        var factor = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        factor
            .Setup(x =>
                x.BeginAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ResolvedConnection>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<InteractiveLocale>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(InteractiveSecondFactorBeginResult.Refused("unused"))
            .Verifiable(Times.Never());
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Totp,
            delivered: false
        );

        var result = await PostSecondFactorChooserAsync(
            connection,
            factor,
            mockAuthentication,
            refuses: false,
            postedKind: "unknown",
            cancellationToken: CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login", redirect.Url, StringComparison.Ordinal);
    }

    #endregion

    #region Sign-in Enrollment Tests

    [Fact]
    public async Task PostLoginAsync_MfaRequiredAndNoAuthenticator_RedirectsToTheEnrollment()
    {
        var factor = CreateEnrollableFactor(holdsCredential: false);
        var enroller = CreateEnroller(canEnroll: true, confirmed: null);
        SignInEnroller = enroller.Object;
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.PendingSignInSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.Is<AuthenticationProperties?>(properties =>
                        properties != null
                        && !string.IsNullOrEmpty(properties.Items["enrollment_binding"])
                        && properties.Items["second_factor_kinds"] == SecondFactorKinds.Totp
                        && !properties.Items.ContainsKey("second_factor_kind")
                    )
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(mfaRequired: true),
            [factor.Object],
            mockAuthentication,
            selectsLocale: true,
            redirects: true,
            refuses: false,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login/enroll", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostLoginAsync_MfaRequiredAndNoEnrollableKind_RefusesWithAccessDenied()
    {
        var factor = CreateEnrollableFactor(holdsCredential: false);
        var enroller = CreateEnroller(canEnroll: false, confirmed: null);
        SignInEnroller = enroller.Object;

        var result = await PostLoginWithFactorsAsync(
            CreateConnection(mfaRequired: true),
            [factor.Object],
            MockRepository.Create<IAuthenticationService>(),
            selectsLocale: true,
            redirects: true,
            refuses: true,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=access_denied", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostSignInEnrollSetupAsync_Confirmed_CreatesTheSessionWithTheKindsAmr()
    {
        var connection = CreateConnection();
        var factor = CreateEnrollableFactor(holdsCredential: false);
        var enroller = CreateEnroller(
            canEnroll: true,
            confirmed: InteractiveSecondFactorEnrollmentResult.Enrolled("credential-1")
        );
        var mockAcr = MockRepository.Create<IAuthenticationContextReferenceResolver>();
        mockAcr
            .Setup(x =>
                x.ResolveAsync(
                    It.Is<AuthenticationContextReferenceRequest>(request =>
                        request.AuthenticationMethods.SequenceEqual(new[] { "pwd", "otp", "mfa" })
                        && ReferenceEquals(request.Settings, connection.Settings)
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync("urn:acr:mfa")
            .Verifiable();
        var mockAudit = MockRepository.Create<IAuditEventRecorder>();
        mockAudit
            .Setup(x =>
                x.RecordSecondFactorVerifiedAsync(
                    It.IsAny<OpenIdContext>(),
                    "subject-1",
                    null,
                    SecondFactorKinds.Totp
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        ClaimsPrincipal? signedIn = null;
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Totp,
            delivered: false,
            flowId: null,
            bindingId: "binding-1"
        );
        mockAuthentication
            .Setup(x =>
                x.SignInAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName,
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<AuthenticationProperties?>()
                )
            )
            .Callback<HttpContext, string?, ClaimsPrincipal, AuthenticationProperties?>(
                (_, _, principal, _) => signedIn = principal
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await PostSignInEnrollSetupAsync(
            connection,
            factor,
            enroller,
            mockAuthentication,
            mockAcr.Object,
            mockAudit.Object,
            completes: true,
            CancellationToken.None
        );

        Assert.IsType<RedirectHttpResult>(result);
        Assert.NotNull(signedIn);
        Assert.Equal("urn:acr:mfa", signedIn.FindFirst(JoseClaimNames.Payload.Acr)?.Value);
        Assert.Equal(
            ["pwd", "otp", "mfa"],
            signedIn.FindAll(JoseClaimNames.Payload.Amr).Select(claim => claim.Value)
        );
    }

    [Fact]
    public async Task PostSignInEnrollSetupAsync_AccountHoldsAnAuthenticator_RefusesWithAccessDenied()
    {
        var factor = CreateEnrollableFactor(holdsCredential: true);
        var enroller = CreateEnroller(canEnroll: true, confirmed: null);
        var mockAuthentication = SetupPendingAuthentication(
            SecondFactorKinds.Totp,
            delivered: false,
            flowId: null,
            bindingId: "binding-1"
        );

        var result = await PostSignInEnrollSetupAsync(
            CreateConnection(),
            factor,
            enroller,
            mockAuthentication,
            MockRepository.Create<IAuthenticationContextReferenceResolver>().Object,
            MockRepository.Create<IAuditEventRecorder>().Object,
            completes: false,
            CancellationToken.None
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("error=access_denied", redirect.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetSignInEnrollPageAsync_NoPendingSignIn_RedirectsToTheLogin()
    {
        var factor = CreateFactor(SecondFactorKinds.Totp, isStandalone: true, raises: true);
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);
        var mockAuthentication = SetupNoPendingAuthentication();

        var result = await GetPageAsync(
            (handler, httpContext) => handler.GetSignInEnrollPageAsync(httpContext),
            mockAuthentication,
            catalog
        );

        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Contains("/account/login", redirect.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("/account/login/enroll", redirect.Url, StringComparison.Ordinal);
    }

    #endregion

    #region Helpers

    private ResolvedConnection CreateRedirectConnection(
        IConnectionStrategy strategy,
        string name,
        string displayName
    ) =>
        new()
        {
            Connection = new PersistedConnectionBuilder
            {
                TenantId = "acme",
                ConnectionId = "connection-" + name,
                Name = name,
                Strategy = "oidc",
                DisplayName = displayName,
            }.BuildSignInProjection(),
            Strategy = strategy,
            Settings = MockRepository.Create<IReadOnlySettingCollection>().Object,
        };

    // A standalone TOTP kind that raises the authentication context, whose account holds a credential or not. Its
    // members are strict, and a member that some paths never read is verifiable at any count.
    private Mock<IInteractiveSecondFactor> CreateEnrollableFactor(bool holdsCredential)
    {
        var anyTimes = Times.Between(0, int.MaxValue, Moq.Range.Inclusive);
        var mockFactor = MockRepository.Create<IInteractiveSecondFactor>();
        mockFactor.SetupGet(x => x.Kind).Returns(SecondFactorKinds.Totp).Verifiable(anyTimes);
        mockFactor.SetupGet(x => x.IsStandalone).Returns(true).Verifiable(anyTimes);
        mockFactor.SetupGet(x => x.RaisesAuthenticationContext).Returns(true).Verifiable(anyTimes);
        mockFactor
            .SetupGet(x => x.AuthenticationMethods)
            .Returns(["otp", "mfa"])
            .Verifiable(anyTimes);
        mockFactor
            .Setup(x => x.IsEnabled(It.IsAny<ResolvedConnection>()))
            .Returns(true)
            .Verifiable(anyTimes);
        mockFactor
            .Setup(x =>
                x.GetStateAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ResolvedConnection>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                InteractiveSecondFactorState.Create(
                    holdsCredential: holdsCredential,
                    canComplete: holdsCredential
                )
            )
            .Verifiable(anyTimes);
        return mockFactor;
    }

    // The enroller of the TOTP kind, which can enroll the account or not and confirms a code with the result given. Its
    // members are strict, and a member that some paths never read is verifiable at any count.
    private Mock<IInteractiveSecondFactorEnroller> CreateEnroller(
        bool canEnroll,
        InteractiveSecondFactorEnrollmentResult? confirmed
    )
    {
        var anyTimes = Times.Between(0, int.MaxValue, Moq.Range.Inclusive);
        var mockEnroller = MockRepository.Create<IInteractiveSecondFactorEnroller>();
        mockEnroller.SetupGet(x => x.Kind).Returns(SecondFactorKinds.Totp).Verifiable(anyTimes);
        mockEnroller.SetupGet(x => x.RequiresScript).Returns(false).Verifiable(anyTimes);
        mockEnroller.SetupGet(x => x.MaxNameLength).Returns(50).Verifiable(anyTimes);
        mockEnroller
            .Setup(x => x.GetDisplayName(It.IsAny<InteractiveLocale>()))
            .Returns("Authenticator app")
            .Verifiable(anyTimes);
        mockEnroller
            .Setup(x =>
                x.CanEnrollAsync(
                    It.IsAny<InteractiveSecondFactorEnrollmentContext>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(canEnroll)
            .Verifiable(anyTimes);

        if (confirmed is not null)
        {
            mockEnroller
                .Setup(x =>
                    x.ConfirmAsync(
                        It.Is<InteractiveSecondFactorEnrollmentContext>(context =>
                            context.BindingId == "binding-1"
                        ),
                        "flow-9",
                        It.Is<Secret<char>>(secret => SecretArguments.Reveals(secret, "123456")),
                        "Phone",
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(confirmed)
                .Verifiable();
        }

        return mockEnroller;
    }

    // Posts the setup form of an enrollment during a sign-in, whose pending sign-in cookie the authentication service
    // mock answers and whose completion or refusal the test names.
    private async ValueTask<IResult> PostSignInEnrollSetupAsync(
        ResolvedConnection connection,
        Mock<IInteractiveSecondFactor> factor,
        Mock<IInteractiveSecondFactorEnroller> enroller,
        Mock<IAuthenticationService> mockAuthentication,
        IAuthenticationContextReferenceResolver acrResolver,
        IAuditEventRecorder auditEventRecorder,
        bool completes,
        CancellationToken cancellationToken
    )
    {
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);
        var enrollers = new InteractiveSecondFactorEnrollers(catalog, [enroller.Object]);

        var mockLocales = MockRepository.Create<IUiLocaleCatalog>();
        mockLocales.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockSettings = MockRepository.Create<IReadOnlySettingCollection>();
        mockLocales
            .Setup(x => x.Select(mockSettings.Object, It.IsAny<IEnumerable<string>>()))
            .Returns(TestLocales.Xx)
            .Verifiable();
        var mockProvider = MockRepository.Create<IReadOnlySettingCollectionProvider>();
        mockProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        mockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockContext
            .Setup(x => x.GetSubjectId(It.IsAny<ClaimsPrincipal>()))
            .Returns("subject-1")
            .Verifiable();
        var mockRefusal = MockRepository.Create<IContinueRefusalService>();
        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        if (completes)
        {
            var mockMediator = MockRepository.Create<IMediator>();
            mockMediator
                .Setup(x =>
                    x.SendAsync(
                        It.IsAny<ValidateSubjectStandingCommand>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .Returns(ValueTask.CompletedTask)
                .Verifiable();
            mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        }
        else
        {
            var mockError = new Mock<IOpenIdError>(MockBehavior.Loose);
            var mockErrorFactory = MockRepository.Create<IOpenIdErrorFactory>();
            mockErrorFactory
                .Setup(x => x.Create(It.IsAny<string>()))
                .Returns(mockError.Object)
                .Verifiable();
            mockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();
            mockRefusal
                .Setup(x =>
                    x.RefuseAsync(
                        mockContext.Object,
                        "/",
                        It.IsAny<IOpenIdError>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(ReadOnlyEndpointDisposition.UnHandled())
                .Verifiable();
            mockTenantResolver
                .Setup(x => x.GetTenantRoute())
                .Returns(RoutePatternFactory.Parse("/{tenantId}"))
                .Verifiable();
        }

        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();
        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        mockConnectionResolver
            .Setup(x =>
                x.GetByIdOrDefaultAsync(
                    mockContext.Object,
                    "connection-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(connection)
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockLocales.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            continueRefusalService: mockRefusal.Object,
            secondFactorCatalog: catalog,
            authenticationContextReferenceResolver: acrResolver,
            sessionProofs: CreateSessionProofs(
                mockContext.Object,
                starts: completes,
                hasFactor: true
            ),
            secondFactorEnrollers: enrollers,
            auditEventRecorder: auditEventRecorder
        );

        var httpContext = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            RequestAborted = cancellationToken,
        };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        return await handler.PostSignInEnrollSetupAsync(
            httpContext,
            SecondFactorKinds.Totp,
            "flow-9",
            "123456",
            "Phone"
        );
    }

    private ResolvedConnection CreateConnection(
        bool passwordResetEnabled = true,
        bool emailVerificationEnabled = true,
        string name = "local",
        bool? mfaRequired = null,
        bool? emailMfaRequired = null
    )
    {
        var mockConnectionSettings = MockRepository.Create<IReadOnlySettingCollection>();
        mockConnectionSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.PasswordResetEnabled))
            .Returns(passwordResetEnabled);
        mockConnectionSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.EmailVerificationEnabled))
            .Returns(emailVerificationEnabled);
        if (mfaRequired is { } mfa)
        {
            mockConnectionSettings
                .Setup(x => x.GetValue(OpenIdSettingKeys.MfaRequired))
                .Returns(mfa)
                .Verifiable();
        }

        if (emailMfaRequired is { } emailMfa)
        {
            mockConnectionSettings
                .Setup(x => x.GetValue(OpenIdSettingKeys.EmailMfaRequired))
                .Returns(emailMfa)
                .Verifiable();
        }

        return new ResolvedConnection
        {
            Connection = new PersistedConnectionBuilder
            {
                TenantId = "acme",
                ConnectionId = "connection-1",
                Name = name,
            }.BuildSignInProjection(),
            Strategy = MockRepository.Create<IConnectionStrategy>().Object,
            Settings = mockConnectionSettings.Object,
        };
    }

    private Mock<IInteractiveSecondFactor> CreateFactor(
        string kind,
        bool? isStandalone = null,
        bool? raises = null,
        InteractiveSecondFactorState? state = null,
        InteractiveSecondFactorBeginResult? beginResult = null,
        bool readsKind = true
    )
    {
        var mockFactor = MockRepository.Create<IInteractiveSecondFactor>();
        if (readsKind)
        {
            mockFactor.SetupGet(x => x.Kind).Returns(kind).Verifiable();
        }

        if (isStandalone is { } standalone)
        {
            mockFactor.SetupGet(x => x.IsStandalone).Returns(standalone).Verifiable();
        }

        if (raises is { } raisesContext)
        {
            mockFactor
                .SetupGet(x => x.RaisesAuthenticationContext)
                .Returns(raisesContext)
                .Verifiable();
        }

        if (state is not null)
        {
            mockFactor
                .Setup(x =>
                    x.GetStateAsync(
                        It.IsAny<OpenIdContext>(),
                        It.IsAny<ResolvedConnection>(),
                        It.IsAny<ClaimsPrincipal>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(state)
                .Verifiable();
        }

        if (beginResult is not null)
        {
            mockFactor
                .Setup(x =>
                    x.BeginAsync(
                        It.IsAny<OpenIdContext>(),
                        It.IsAny<ResolvedConnection>(),
                        It.IsAny<ClaimsPrincipal>(),
                        It.IsAny<InteractiveLocale>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(beginResult)
                .Verifiable();
        }

        return mockFactor;
    }

    // Posts a login of a verified password whose connection and catalog the test names, with the pending and the
    // session cookie schemes answered by the authentication service mock the test sets up.
    private async ValueTask<IResult> PostLoginWithFactorsAsync(
        ResolvedConnection connection,
        IReadOnlyList<IInteractiveSecondFactor> factors,
        Mock<IAuthenticationService> mockAuthentication,
        bool selectsLocale,
        bool redirects,
        bool refuses,
        CancellationToken cancellationToken
    )
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();

        var mockMediator = MockRepository.Create<IMediator>();
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.IsAny<ValidateSubjectStandingCommand>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        mockContext
            .Setup(x => x.GetSubjectId(It.IsAny<ClaimsPrincipal>()))
            .Returns("subject-1")
            .Verifiable();
        mockContext
            .Setup(x => x.NormalizeSubjectId(It.IsAny<ClaimsPrincipal>(), string.Empty))
            .Returns((ClaimsPrincipal user, string _) => user)
            .Verifiable();
        if (selectsLocale)
        {
            var mockSettings = MockRepository.Create<IReadOnlySettingCollection>();
            mockCatalog
                .Setup(x => x.Select(mockSettings.Object, It.IsAny<IEnumerable<string>>()))
                .Returns(TestLocales.Xx)
                .Verifiable();
            var mockProvider = MockRepository.Create<IReadOnlySettingCollectionProvider>();
            mockProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
            var mockTenant = MockRepository.Create<OpenIdTenant>();
            mockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
            mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        }

        var mockRefusal = MockRepository.Create<IContinueRefusalService>();
        if (refuses)
        {
            var mockError = new Mock<IOpenIdError>(MockBehavior.Loose);
            var mockErrorFactory = MockRepository.Create<IOpenIdErrorFactory>();
            mockErrorFactory
                .Setup(x => x.Create(It.IsAny<string>()))
                .Returns(mockError.Object)
                .Verifiable();
            mockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();
            mockRefusal
                .Setup(x =>
                    x.RefuseAsync(
                        mockContext.Object,
                        "/",
                        It.IsAny<IOpenIdError>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(ReadOnlyEndpointDisposition.UnHandled())
                .Verifiable();
        }

        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Sid, "session-1"),
                    new Claim(ConnectionClaimTypes.Connection, "connection-1"),
                ],
                authenticationType: "password"
            )
        );
        var mockVerifier = MockRepository.Create<IInteractiveCredentialVerifier>();
        mockVerifier
            .Setup(x =>
                x.VerifyCredentialAsync(
                    mockContext.Object,
                    connection,
                    "alice",
                    It.IsAny<Secret<char>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(principal)
            .Verifiable();
        var mockPrincipalResolver = MockRepository.Create<IPrincipalResolver>();
        mockPrincipalResolver
            .Setup(x =>
                x.ResolvePrincipalIdAsync(
                    mockContext.Object,
                    It.Is<ConnectionIdentity>(identity =>
                        identity.Connection == connection
                        && identity.Subject == "subject-1"
                        && identity.User == principal
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(string.Empty)
            .Verifiable();

        var mockConnections = MockRepository.Create<ISignInConnectionService>();
        mockConnections
            .Setup(x => x.SelectAsync(mockContext.Object, "/", "", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ConnectionSelection { Connection = connection })
            .Verifiable();
        IInteractiveSecondFactorCatalog secondFactorCatalog;
        InteractiveSecondFactorEnrollers? enrollers = null;
        if (SignInEnroller is not { } enroller)
        {
            var mockSecondFactors = MockRepository.Create<IInteractiveSecondFactorCatalog>();
            mockSecondFactors.SetupGet(x => x.Factors).Returns(factors).Verifiable();
            secondFactorCatalog = mockSecondFactors.Object;
        }
        else
        {
            secondFactorCatalog = new DefaultInteractiveSecondFactorCatalog(factors);
            enrollers = new InteractiveSecondFactorEnrollers(secondFactorCatalog, [enroller]);
        }

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        if (redirects)
        {
            mockTenantResolver
                .Setup(x => x.GetTenantRoute())
                .Returns(RoutePatternFactory.Parse("/{tenantId}"))
                .Verifiable();
        }

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            signInConnectionService: mockConnections.Object,
            credentialVerifier: mockVerifier.Object,
            principalResolver: mockPrincipalResolver.Object,
            continueRefusalService: mockRefusal.Object,
            secondFactorCatalog: secondFactorCatalog,
            secondFactorEnrollers: enrollers,
            sessionProofs: CreateSessionProofs(
                mockContext.Object,
                starts: !redirects && !refuses,
                hasFactor: false
            )
        );

        var httpContext = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            RequestAborted = cancellationToken,
        };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        return await handler.PostLoginAsync(
            httpContext,
            "alice",
            "secret",
            connection: "",
            returnUrl: null,
            uiLocales: null
        );
    }

    private static void SetupComplete(
        Mock<IInteractiveSecondFactor> factor,
        InteractiveSecondFactorCompleteResult completeResult
    ) =>
        factor
            .Setup(x =>
                x.CompleteAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ResolvedConnection>(),
                    It.IsAny<ClaimsPrincipal>(),
                    "flow-9",
                    It.Is<Secret<char>>(secret => secret.Length > 0),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(completeResult)
            .Verifiable();

    // The pending sign-in cookie of a principal whose password and first factor are verified, which the authentication
    // service mock answers for the pending scheme and signs out.
    private Mock<IAuthenticationService> SetupPendingAuthentication(
        string kind,
        bool delivered,
        bool signsOut = true,
        IReadOnlyList<string>? offeredKinds = null,
        string? flowId = "flow-9",
        string? bindingId = null
    )
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Sid, "session-1"),
                    new Claim(ConnectionClaimTypes.Connection, "connection-1"),
                    new Claim(JoseClaimNames.Payload.Amr, "pwd"),
                    new Claim(JoseClaimNames.Payload.Acr, "urn:acr:first"),
                    new Claim(JoseClaimNames.Payload.Idp, "local"),
                ],
                authenticationType: "password"
            )
        );
        var properties = InteractiveAuthenticationEndpointHandler.CreatePendingSignInProperties(
            kind,
            flowId,
            delivered,
            offeredKinds ?? [kind],
            "/",
            languageTag: null,
            pending: null
        );
        if (bindingId is not null)
        {
            properties.Items["enrollment_binding"] = bindingId;
        }

        var ticket = new AuthenticationTicket(
            principal,
            properties,
            InteractiveAuthenticationDefaults.PendingSignInSchemeName
        );
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.AuthenticateAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.PendingSignInSchemeName
                )
            )
            .ReturnsAsync(AuthenticateResult.Success(ticket))
            .Verifiable();
        if (signsOut)
        {
            mockAuthentication
                .Setup(x =>
                    x.SignOutAsync(
                        It.IsAny<HttpContext>(),
                        InteractiveAuthenticationDefaults.PendingSignInSchemeName,
                        It.IsAny<AuthenticationProperties?>()
                    )
                )
                .Returns(Task.CompletedTask)
                .Verifiable();
        }

        return mockAuthentication;
    }

    private async ValueTask<IResult> PostSignInCodeAsync(
        ResolvedConnection connection,
        Mock<IInteractiveSecondFactor> factor,
        IPasswordAttemptLimiter limiter,
        IAuthenticationContextReferenceResolver acrResolver,
        Mock<IAuthenticationService> mockAuthentication,
        string code,
        IPostCommitSecurityEffects? postCommitSecurityEffects,
        bool completes,
        string? subjectId = "subject-1",
        Exception? proofFailure = null,
        CancellationToken cancellationToken = default
    )
    {
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);

        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();

        var mockContext = MockRepository.Create<OpenIdContext>();
        mockContext
            .Setup(x => x.GetSubjectId(It.IsAny<ClaimsPrincipal>()))
            .Returns(subjectId)
            .Verifiable();
        if (completes)
        {
            var mockMediator = MockRepository.Create<IMediator>();
            mockMediator
                .Setup(x =>
                    x.SendAsync(
                        It.IsAny<ValidateSubjectStandingCommand>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .Returns(ValueTask.CompletedTask)
                .Verifiable();
            mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        }

        if (postCommitSecurityEffects is not null || proofFailure is not null)
        {
            var mockTenant = MockRepository.Create<OpenIdTenant>();
            mockTenant.SetupGet(x => x.TenantId).Returns("acme").Verifiable();
            mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        }

        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();

        // A principal without a subject ends the pending sign-in before its connection is resolved.
        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        if (subjectId is not null)
        {
            mockConnectionResolver
                .Setup(x =>
                    x.GetByIdOrDefaultAsync(
                        mockContext.Object,
                        "connection-1",
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(connection)
                .Verifiable();
        }

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        if (!completes)
        {
            mockTenantResolver
                .Setup(x => x.GetTenantRoute())
                .Returns(RoutePatternFactory.Parse("/{tenantId}"))
                .Verifiable();
        }

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            secondFactorCatalog: catalog,
            passwordAttemptLimiter: limiter,
            authenticationContextReferenceResolver: acrResolver,
            postCommitSecurityEffects: postCommitSecurityEffects,
            sessionProofs: CreateSessionProofs(
                mockContext.Object,
                starts: completes,
                hasFactor: postCommitSecurityEffects is not null,
                failure: proofFailure
            )
        );

        var httpContext = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            RequestAborted = cancellationToken,
        };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        return await handler.PostSignInCodeAsync(httpContext, code, action: null);
    }

    // The proofs a completed sign-in starts for its session, with whether a second factor that raises the
    // authentication context completed it, on a token of its own while the request's can't be canceled; a sign-in that
    // doesn't complete starts none.
    private IInteractiveSessionProofs CreateSessionProofs(
        OpenIdContext openIdContext,
        bool starts,
        bool hasFactor,
        Exception? failure = null
    )
    {
        var mockProofs = MockRepository.Create<IInteractiveSessionProofs>();
        mockProofs
            .Setup(x =>
                x.StartAsync(
                    openIdContext,
                    "session-1",
                    hasFactor,
                    It.Is<CancellationToken>(token => token.CanBeCanceled)
                )
            )
            .Returns(() =>
                failure is null ? ValueTask.CompletedTask : ValueTask.FromException(failure)
            )
            .Verifiable(starts ? Times.Once() : Times.Never());
        return mockProofs.Object;
    }

    private sealed record FakeEnvironmentType(string TypeName, bool IsProduction)
        : ITenantEnvironmentType
    {
        public IReadOnlyCollection<string> SecurityProfiles { get; } = [];
    }

    // The pending sign-in cookie scheme answering that no sign-in is pending.
    private Mock<IAuthenticationService> SetupNoPendingAuthentication()
    {
        var mockAuthentication = MockRepository.Create<IAuthenticationService>();
        mockAuthentication
            .Setup(x =>
                x.AuthenticateAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.PendingSignInSchemeName
                )
            )
            .ReturnsAsync(AuthenticateResult.NoResult())
            .Verifiable();
        return mockAuthentication;
    }

    private static async ValueTask<string> ReadHtmlAsync(
        IResult result,
        CancellationToken cancellationToken = default
    )
    {
        await using var body = new MemoryStream();
        var httpContext = new DefaultHttpContext
        {
            Response = { Body = body },
            RequestAborted = cancellationToken,
        };
        await result.ExecuteAsync(httpContext);
        var bytes = body.ToArray();
        return SecureEncoding.UTF8.GetString(bytes);
    }

    // A GET of a page of the pending sign-in, built as PostSignInCodeAsync builds its handler. A request that reaches
    // the page's document also reads the tenant's branding, its locale and the antiforgery tokens, which only
    // rendersPage sets up, so a path that wrongly reaches them fails the strict mocks.
    private async ValueTask<IResult> GetPageAsync(
        Func<InteractiveAuthenticationEndpointHandler, HttpContext, ValueTask<IResult>> call,
        Mock<IAuthenticationService> mockAuthentication,
        IInteractiveSecondFactorCatalog catalog,
        bool rendersPage = false,
        ISignInConnectionService? signInConnectionService = null,
        string? queryString = null,
        ResolvedConnection? connection = null,
        CancellationToken cancellationToken = default
    )
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockSettings = MockRepository.Create<IReadOnlySettingCollection>();
        var mockProvider = MockRepository.Create<IReadOnlySettingCollectionProvider>();
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        var mockContext = MockRepository.Create<OpenIdContext>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        if (connection is not null)
        {
            mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();
            mockConnectionResolver
                .Setup(x =>
                    x.GetByIdOrDefaultAsync(
                        mockContext.Object,
                        "connection-1",
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(connection)
                .Verifiable();
        }

        var mockAntiforgery = MockRepository.Create<IAntiforgery>();
        var mockEnvironments = MockRepository.Create<ITenantEnvironmentCatalog>();
        if (rendersPage)
        {
            mockCatalog
                .Setup(x => x.Select(mockSettings.Object, It.IsAny<IEnumerable<string>>()))
                .Returns(TestLocales.Xx)
                .Verifiable();
            mockSettings
                .Setup(x => x.GetValue(It.IsAny<SettingKey<string>>()))
                .Returns(string.Empty)
                .Verifiable();
            mockProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
            mockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
            mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
            mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();
            var tokens = new AntiforgeryTokenSet(
                "request-token",
                "cookie-token",
                "field",
                "header"
            );
            mockAntiforgery
                .Setup(x => x.GetAndStoreTokens(It.IsAny<HttpContext>()))
                .Returns(tokens)
                .Verifiable();
            var environmentType = new FakeEnvironmentType("production", IsProduction: true);
            mockEnvironments
                .Setup(x => x.GetEffectiveType(mockSettings.Object))
                .Returns(environmentType)
                .Verifiable();
        }

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            secondFactorCatalog: catalog,
            signInConnectionService: signInConnectionService,
            antiforgery: mockAntiforgery.Object,
            tenantEnvironmentCatalog: mockEnvironments.Object
        );

        var httpContext = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            RequestAborted = cancellationToken,
        };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";
        if (queryString is not null)
        {
            httpContext.Request.QueryString = new QueryString(queryString);
        }

        return await call(handler, httpContext);
    }

    private async ValueTask<IResult> PostSecondFactorChooserAsync(
        ResolvedConnection connection,
        Mock<IInteractiveSecondFactor> factor,
        Mock<IAuthenticationService> mockAuthentication,
        bool refuses,
        string? postedKind = null,
        CancellationToken cancellationToken = default
    )
    {
        var catalog = new DefaultInteractiveSecondFactorCatalog([factor.Object]);

        // A post that names no offered kind ends before the request's tenant, settings and connection are read.
        var reachesFactor = postedKind is null;

        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockSettings = MockRepository.Create<IReadOnlySettingCollection>();
        var mockProvider = MockRepository.Create<IReadOnlySettingCollectionProvider>();
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        var mockContext = MockRepository.Create<OpenIdContext>();
        if (reachesFactor)
        {
            mockCatalog
                .Setup(x => x.Select(mockSettings.Object, It.IsAny<IEnumerable<string>>()))
                .Returns(TestLocales.Xx)
                .Verifiable();
            mockProvider.SetupGet(x => x.Collection).Returns(mockSettings.Object).Verifiable();
            mockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
            mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        }

        var mockRefusal = MockRepository.Create<IContinueRefusalService>();
        if (refuses)
        {
            var mockError = new Mock<IOpenIdError>(MockBehavior.Loose);
            var mockErrorFactory = MockRepository.Create<IOpenIdErrorFactory>();
            mockErrorFactory
                .Setup(x => x.Create(It.IsAny<string>()))
                .Returns(mockError.Object)
                .Verifiable();
            mockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();
            mockRefusal
                .Setup(x =>
                    x.RefuseAsync(
                        mockContext.Object,
                        "/",
                        It.IsAny<IOpenIdError>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(ReadOnlyEndpointDisposition.UnHandled())
                .Verifiable();
        }

        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        if (reachesFactor)
        {
            mockFeature.SetupGet(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();
            mockConnectionResolver
                .Setup(x =>
                    x.GetByIdOrDefaultAsync(
                        mockContext.Object,
                        "connection-1",
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(connection)
                .Verifiable();
        }

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        mockTenantResolver
            .Setup(x => x.GetTenantRoute())
            .Returns(RoutePatternFactory.Parse("/{tenantId}"))
            .Verifiable();

        await using var serviceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(mockAuthentication.Object)
            .BuildServiceProvider();
        using var bundle = new SinglePageBundle<InteractiveBundleShell>(null, _ => null);
        var handler = CreateHandler(
            mockCatalog.Object,
            mockTenantResolver.Object,
            serviceProvider,
            bundle,
            connectionResolver: mockConnectionResolver.Object,
            continueRefusalService: mockRefusal.Object,
            secondFactorCatalog: catalog
        );

        var httpContext = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            RequestAborted = cancellationToken,
        };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";

        return await handler.PostSecondFactorChooserAsync(
            httpContext,
            postedKind ?? factor.Object.Kind
        );
    }

    private InteractiveAuthenticationEndpointHandler CreateHandler(
        IUiLocaleCatalog localeCatalog,
        ITenantResolver tenantResolver,
        IServiceProvider serviceProvider,
        SinglePageBundle<InteractiveBundleShell> bundle,
        IInteractivePasswordResetter? passwordResetter = null,
        ISignInConnectionService? signInConnectionService = null,
        IConnectionResolver? connectionResolver = null,
        IInteractiveEmailVerifier? emailVerifier = null,
        ISessionService? sessionService = null,
        IInteractiveCredentialVerifier? credentialVerifier = null,
        IPrincipalResolver? principalResolver = null,
        IContinueRefusalService? continueRefusalService = null,
        IInteractiveSecondFactorCatalog? secondFactorCatalog = null,
        IPasswordAttemptLimiter? passwordAttemptLimiter = null,
        IAuthenticationContextReferenceResolver? authenticationContextReferenceResolver = null,
        IPostCommitSecurityEffects? postCommitSecurityEffects = null,
        IAntiforgery? antiforgery = null,
        ITenantEnvironmentCatalog? tenantEnvironmentCatalog = null,
        IInteractiveSessionProofs? sessionProofs = null,
        IInteractiveSecondFactorManager? secondFactorManager = null,
        IUpstreamPrincipalFactory? upstreamPrincipalFactory = null,
        RedirectSignInTransactions? redirectSignInTransactions = null,
        ILogger<InteractiveAuthenticationEndpointHandler>? logger = null,
        InteractiveSecondFactorEnrollers? secondFactorEnrollers = null,
        IAuditEventRecorder? auditEventRecorder = null
    )
    {
        var factorCatalog =
            secondFactorCatalog ?? MockRepository.Create<IInteractiveSecondFactorCatalog>().Object;
        var securityEffects =
            postCommitSecurityEffects ?? MockRepository.Create<IPostCommitSecurityEffects>().Object;
        var enrollers =
            secondFactorEnrollers
            ?? new InteractiveSecondFactorEnrollers(
                new DefaultInteractiveSecondFactorCatalog([]),
                []
            );
        return new InteractiveAuthenticationEndpointHandler(
            credentialVerifier ?? MockRepository.Create<IInteractiveCredentialVerifier>().Object,
            principalResolver ?? MockRepository.Create<IPrincipalResolver>().Object,
            MockRepository.Create<IConsentService>().Object,
            signInConnectionService ?? MockRepository.Create<ISignInConnectionService>().Object,
            connectionResolver ?? MockRepository.Create<IConnectionResolver>().Object,
            continueRefusalService ?? MockRepository.Create<IContinueRefusalService>().Object,
            MockRepository.Create<IInteractivePasswordChanger>().Object,
            passwordResetter ?? MockRepository.Create<IInteractivePasswordResetter>().Object,
            emailVerifier ?? MockRepository.Create<IInteractiveEmailVerifier>().Object,
            factorCatalog,
            new InteractiveSecondFactorVerifier(
                factorCatalog,
                passwordAttemptLimiter ?? MockRepository.Create<IPasswordAttemptLimiter>().Object,
                securityEffects
            ),
            secondFactorManager ?? MockRepository.Create<IInteractiveSecondFactorManager>().Object,
            enrollers,
            auditEventRecorder ?? MockRepository.Create<IAuditEventRecorder>().Object,
            new InteractiveSessionProofRecorder(
                sessionProofs ?? MockRepository.Create<IInteractiveSessionProofs>().Object,
                TimeProvider.System,
                Logger
            ),
            authenticationContextReferenceResolver
                ?? MockRepository.Create<IAuthenticationContextReferenceResolver>().Object,
            sessionService ?? MockRepository.Create<ISessionService>().Object,
            securityEffects,
            TimeProvider.System,
            antiforgery ?? MockRepository.Create<IAntiforgery>().Object,
            bundle,
            new InteractiveSurfacePaths(
                tenantResolver,
                serviceProvider.GetRequiredService<TemplateBinderFactory>()
            ),
            tenantEnvironmentCatalog ?? MockRepository.Create<ITenantEnvironmentCatalog>().Object,
            new InteractiveLocaleSelector(localeCatalog),
            upstreamPrincipalFactory ?? MockRepository.Create<IUpstreamPrincipalFactory>().Object,
            redirectSignInTransactions
                ?? new RedirectSignInTransactions(
                    MockRepository.Create<NCode.Coordination.IRecordService>().Object,
                    Options.Create(
                        new NCode.Coordination.CoordinationHostOptions { Cluster = "test" }
                    ),
                    TimeProvider.System
                ),
            Options.Create(new InteractiveAuthenticationOptions()),
            logger ?? NullLogger<InteractiveAuthenticationEndpointHandler>.Instance
        );
    }

    #endregion
}
