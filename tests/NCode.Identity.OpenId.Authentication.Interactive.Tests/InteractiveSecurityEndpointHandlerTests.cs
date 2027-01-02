// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.Passwords;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Jose;
using NCode.Jose.Json;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class InteractiveSecurityEndpointHandlerTests : IAsyncLifetime
{
    private const string SecurityPath = "/acme/account/security";
    private const string ConfirmPath = "/acme/account/security/confirm";
    private const string EnrollPath = "/acme/account/security/enroll";
    private const string ConfirmForSecurity =
        ConfirmPath + "?ReturnUrl=%2Facme%2Faccount%2Fsecurity";
    private const string EnrollFlow = EnrollPath + "?kind=totp&flow=flow-1";
    private const string ConfirmForEnroll =
        ConfirmPath
        + "?ReturnUrl=%2Facme%2Faccount%2Fsecurity%2Fenroll%3Fkind%3Dtotp%26flow%3Dflow-1";
    private const string AttemptKey = "second-factor:subject-1";

    private static DateTimeOffset CreatedWhen { get; } = new(2026, 12, 31, 9, 30, 0, TimeSpan.Zero);
    private static DateTimeOffset ExpiresWhen { get; } = new(2027, 1, 1, 12, 5, 0, TimeSpan.Zero);

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<OpenIdContext> MockContext { get; }
    private Mock<OpenIdTenant> MockTenant { get; }
    private Mock<IReadOnlySettingCollection> MockSettings { get; }
    private Mock<IUiLocaleCatalog> MockLocales { get; }
    private Mock<IInteractiveSessionProofs> MockProofs { get; }
    private Mock<IAntiforgery> MockAntiforgery { get; }
    private Mock<ITenantEnvironmentCatalog> MockEnvironments { get; }
    private Mock<IInteractiveSecondFactorManager> MockManager { get; }
    private Mock<IInteractiveSecondFactorEnroller> MockEnroller { get; }
    private Mock<IInteractivePasswordConfirmer> MockConfirmer { get; }
    private Mock<IPostCommitSecurityEffects> MockEffects { get; }
    private Mock<IPasswordAttemptLimiter> MockLimiter { get; }
    private Mock<IAuthenticationService> MockAuthentication { get; }
    private ClaimsPrincipal Principal { get; }
    private ResolvedConnection Connection { get; }
    private ServiceProvider ServiceProvider { get; }
    private SinglePageBundle<InteractiveBundleShell> Bundle { get; } = new(null, _ => null);

    private FakeLogger<InteractiveSessionProofRecorder> Logger { get; } = new();

    // The proof of the session, which the handler's calls read and change as the coordination record does.
    private InteractiveSessionProof? Proof { get; set; }

    // Whether the session of the cookie is still active.
    private bool IsSessionActive { get; set; } = true;

    // The kind the enroller reports.
    private string EnrollerKind { get; set; } = "totp";

    public InteractiveSecurityEndpointHandlerTests()
    {
        Principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Sid, "session-1"),
                    new Claim(ConnectionClaimTypes.Connection, "connection-1"),
                ],
                authenticationType: "password"
            )
        );
        Connection = new ResolvedConnection
        {
            Connection = new PersistedConnectionBuilder
            {
                Strategy = ConnectionStrategyNames.Local,
                DisplayName = "Local",
                Options = JsonElements.EmptyObject,
            }.BuildSignInProjection(),
            Strategy = MockRepository.Create<IConnectionStrategy>().Object,
            Settings = MockRepository.Create<IReadOnlySettingCollection>().Object,
        };

        MockSettings = MockRepository.Create<IReadOnlySettingCollection>();
        MockTenant = MockRepository.Create<OpenIdTenant>();
        MockContext = MockRepository.Create<OpenIdContext>();
        MockLocales = MockRepository.Create<IUiLocaleCatalog>();
        MockProofs = MockRepository.Create<IInteractiveSessionProofs>();
        MockAntiforgery = MockRepository.Create<IAntiforgery>();
        MockEnvironments = MockRepository.Create<ITenantEnvironmentCatalog>();

        MockManager = MockRepository.Create<IInteractiveSecondFactorManager>();
        MockEnroller = MockRepository.Create<IInteractiveSecondFactorEnroller>();
        MockConfirmer = MockRepository.Create<IInteractivePasswordConfirmer>();
        MockEffects = MockRepository.Create<IPostCommitSecurityEffects>();
        MockLimiter = MockRepository.Create<IPasswordAttemptLimiter>();
        MockAuthentication = MockRepository.Create<IAuthenticationService>();
        ServiceProvider = new ServiceCollection()
            .AddRouting()
            .AddSingleton(MockAuthentication.Object)
            .BuildServiceProvider();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // The proof recorder logs every exception of its writes, a strict mock's refusal included, so a log entry that no
    // test read and cleared is a write the test doesn't expect.
    public async Task DisposeAsync()
    {
        MockRepository.Verify();
        Assert.Empty(Logger.Collector.GetSnapshot());
        Bundle.Dispose();
        await ServiceProvider.DisposeAsync();
    }

    #region Scaffolding

    private Mock<IInteractiveSecondFactor> CreateFactor(
        string kind,
        bool holdsCredential = false,
        bool canComplete = false,
        bool readsState = true,
        bool isOrdered = false,
        bool isNamed = false,
        bool isOffered = false,
        bool? requiresScript = null
    )
    {
        var mockFactor = MockRepository.Create<IInteractiveSecondFactor>();
        mockFactor.SetupGet(x => x.Kind).Returns(kind).Verifiable();
        mockFactor.SetupGet(x => x.IsStandalone).Returns(true).Verifiable();
        mockFactor.SetupGet(x => x.RaisesAuthenticationContext).Returns(true).Verifiable();

        if (isOrdered)
            mockFactor.SetupGet(x => x.Order).Returns(1).Verifiable();

        if (isNamed)
        {
            mockFactor
                .Setup(x => x.GetDisplayName(TestLocales.Xx))
                .Returns($"Factor {kind}")
                .Verifiable();
        }

        if (isOffered)
            mockFactor.SetupGet(x => x.RequiresScript).Returns(false).Verifiable();
        else if (requiresScript is { } needsScript)
            mockFactor.SetupGet(x => x.RequiresScript).Returns(needsScript).Verifiable();

        if (readsState)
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
                .ReturnsAsync(InteractiveSecondFactorState.Create(holdsCredential, canComplete))
                .Verifiable();
        }

        return mockFactor;
    }

    private void SetupBegin(
        Mock<IInteractiveSecondFactor> mockFactor,
        InteractiveSecondFactorBeginResult result
    ) =>
        mockFactor
            .Setup(x =>
                x.BeginAsync(
                    MockContext.Object,
                    Connection,
                    Principal,
                    TestLocales.Xx,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();

    private static InteractiveSessionProof CreateProof(
        bool hasFactor = false,
        string? pendingKind = null
    ) => new(ExpiresWhen, hasFactor, pendingKind, pendingKind is null ? null : "flow-1");

    private void SetupCredentials(
        params IReadOnlyList<InteractiveSecondFactorCredential>? credentials
    ) =>
        MockManager
            .Setup(x =>
                x.ListOrDefaultAsync(MockContext.Object, Principal, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(credentials)
            .Verifiable();

    private void SetupCanHold(bool canHold = true) =>
        MockManager
            .Setup(x =>
                x.CanHoldAsync(MockContext.Object, Principal, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(canHold)
            .Verifiable();

    private static InteractiveSecondFactorCredential CreateCredential(string kind = "totp") =>
        new()
        {
            CredentialId = "credential-1",
            Kind = kind,
            Name = "Phone",
            CreatedWhen = CreatedWhen,
            IsSuspended = false,
        };

    private void SetupRemove(bool isRemoved) =>
        MockManager
            .Setup(x =>
                x.RemoveAsync(
                    MockContext.Object,
                    Principal,
                    "credential-1",
                    TestLocales.Xx,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(isRemoved)
            .Verifiable();

    private void SetupRename(string name, bool isRenamed) =>
        MockManager
            .Setup(x =>
                x.RenameAsync(
                    MockContext.Object,
                    Principal,
                    "credential-1",
                    name,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(isRenamed)
            .Verifiable();

    private bool IsEnrollmentContext(InteractiveSecondFactorEnrollmentContext context) =>
        context.OpenIdContext == MockContext.Object
        && context.Connection == Connection
        && context.Principal == Principal
        && context.BindingId == "session-1"
        && context.Locale == TestLocales.Xx;

    private void SetupConfirmEnrollment(
        string name,
        InteractiveSecondFactorEnrollmentResult result
    ) =>
        MockEnroller
            .Setup(x =>
                x.ConfirmAsync(
                    It.Is<InteractiveSecondFactorEnrollmentContext>(context =>
                        IsEnrollmentContext(context)
                    ),
                    "flow-1",
                    It.Is<Secret<char>>(secret => SecretArguments.Reveals(secret, "123456")),
                    name,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();

    private void SetupPassword(bool isConfirmed) =>
        MockConfirmer
            .Setup(x =>
                x.ConfirmPasswordAsync(
                    MockContext.Object,
                    Principal,
                    It.Is<Secret<char>>(secret => SecretArguments.Reveals(secret, "password")),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(isConfirmed)
            .Verifiable();

    // Selecting the locale of a page or a mail reads the tenant's settings.
    private void SetupLocale()
    {
        var mockProvider = MockRepository.Create<IReadOnlySettingCollectionProvider>();
        mockProvider.SetupGet(x => x.Collection).Returns(MockSettings.Object).Verifiable();
        MockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockLocales
            .Setup(x =>
                x.Select(It.IsAny<IReadOnlySettingCollection>(), It.IsAny<IEnumerable<string>>())
            )
            .Returns(TestLocales.Xx)
            .Verifiable();
    }

    // A rendered page also reads the tenant's branding and issues the antiforgery tokens of its forms.
    private void SetupPage()
    {
        SetupLocale();
        MockSettings
            .Setup(x => x.GetValue(It.IsAny<SettingKey<string>>()))
            .Returns(string.Empty)
            .Verifiable();
        var mockEnvironmentType = MockRepository.Create<ITenantEnvironmentType>();
        mockEnvironmentType.SetupGet(x => x.IsProduction).Returns(true).Verifiable();
        MockEnvironments
            .Setup(x => x.GetEffectiveType(It.IsAny<IReadOnlySettingCollection>()))
            .Returns(mockEnvironmentType.Object)
            .Verifiable();
        MockAntiforgery
            .Setup(x => x.GetAndStoreTokens(It.IsAny<HttpContext>()))
            .Returns(new AntiforgeryTokenSet("request-token", "cookie-token", "field", "header"))
            .Verifiable();
    }

    private void SetupEnrollerName() =>
        MockEnroller
            .Setup(x => x.GetDisplayName(TestLocales.Xx))
            .Returns("Authenticator app")
            .Verifiable();

    private void SetupReadProof() =>
        MockProofs
            .Setup(x =>
                x.GetOrDefaultAsync(MockContext.Object, "session-1", It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(() => Proof)
            .Verifiable();

    private void SetupStartProof() =>
        MockProofs
            .Setup(x =>
                x.StartAsync(
                    MockContext.Object,
                    "session-1",
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (OpenIdContext _, string _, bool hasFactor, CancellationToken _) =>
                    Proof = CreateProof(hasFactor)
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupNoStartedProof() =>
        MockProofs
            .Setup(x =>
                x.StartAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<string>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Never());

    private void SetupUpdateProof() =>
        MockProofs
            .Setup(x =>
                x.UpdateAsync(
                    MockContext.Object,
                    "session-1",
                    It.IsAny<Func<InteractiveSessionProof, InteractiveSessionProof>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    string _,
                    Func<InteractiveSessionProof, InteractiveSessionProof> update,
                    CancellationToken _
                ) => Proof = Proof is null ? null : update(Proof)
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupCookie(bool isSignedIn)
    {
        var ticket = new AuthenticationTicket(
            Principal,
            InteractiveAuthenticationDefaults.CookieSchemeName
        );
        MockAuthentication
            .Setup(x =>
                x.AuthenticateAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName
                )
            )
            .ReturnsAsync(
                isSignedIn ? AuthenticateResult.Success(ticket) : AuthenticateResult.NoResult()
            )
            .Verifiable();
    }

    // Calls the handler for a request of the tenant "acme" with the given second-factor kinds. A null
    // resolvesConnection is a request that ends before its connection is read.
    private async ValueTask<IResult> CallAsync(
        Func<InteractiveSecurityEndpointHandler, HttpContext, ValueTask<IResult>> call,
        IReadOnlyList<Mock<IInteractiveSecondFactor>> factors,
        string query,
        bool isSignedIn,
        bool? resolvesConnection,
        bool buildsPaths,
        CancellationToken cancellationToken
    )
    {
        SetupCookie(isSignedIn);
        MockEnroller.SetupGet(x => x.Kind).Returns(EnrollerKind).Verifiable();
        MockLocales.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var mockSessionService = MockRepository.Create<ISessionService>();
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        if (isSignedIn)
        {
            mockSessionService
                .Setup(x =>
                    x.ValidateAndTouchAsync(
                        MockContext.Object,
                        "session-1",
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(IsSessionActive)
                .Verifiable();
            mockFeature.SetupGet(x => x.OpenIdContext).Returns(MockContext.Object).Verifiable();
        }

        var mockConnectionResolver = MockRepository.Create<IConnectionResolver>();
        if (resolvesConnection is { } isResolved)
        {
            MockContext.Setup(x => x.GetSubjectId(Principal)).Returns("subject-1").Verifiable();
            mockConnectionResolver
                .Setup(x =>
                    x.GetByIdOrDefaultAsync(
                        MockContext.Object,
                        "connection-1",
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(isResolved ? Connection : null)
                .Verifiable();
        }

        var mockTenantResolver = MockRepository.Create<ITenantResolver>();
        if (buildsPaths)
        {
            mockTenantResolver
                .Setup(x => x.GetTenantRoute())
                .Returns(RoutePatternFactory.Parse("/{tenantId}"))
                .Verifiable();
        }

        var catalog = new DefaultInteractiveSecondFactorCatalog(
            factors.Select(factor => factor.Object)
        );
        var handler = new InteractiveSecurityEndpointHandler(
            catalog,
            new InteractiveSecondFactorEnrollers(catalog, [MockEnroller.Object]),
            MockManager.Object,
            new InteractiveSecondFactorVerifier(catalog, MockLimiter.Object, MockEffects.Object),
            MockConfirmer.Object,
            MockProofs.Object,
            new InteractiveSessionProofRecorder(MockProofs.Object, new FakeTimeProvider(), Logger),
            MockEffects.Object,
            mockConnectionResolver.Object,
            mockSessionService.Object,
            MockAntiforgery.Object,
            Bundle,
            new InteractiveSurfacePaths(
                mockTenantResolver.Object,
                ServiceProvider.GetRequiredService<TemplateBinderFactory>()
            ),
            MockEnvironments.Object,
            new InteractiveLocaleSelector(MockLocales.Object)
        );
        var httpContext = new DefaultHttpContext
        {
            RequestServices = ServiceProvider,
            RequestAborted = cancellationToken,
        };
        httpContext.Features.Set(mockFeature.Object);
        httpContext.Request.RouteValues["tenantId"] = "acme";
        httpContext.Request.QueryString = new QueryString(query);
        return await call(handler, httpContext);
    }

    private ValueTask<IResult> CallAsync(
        Func<InteractiveSecurityEndpointHandler, HttpContext, ValueTask<IResult>> call,
        Mock<IInteractiveSecondFactor>? factor = null,
        string query = "",
        bool buildsPaths = true,
        CancellationToken cancellationToken = default
    ) =>
        CallAsync(
            call,
            [factor ?? CreateFactor("totp", readsState: false)],
            query,
            isSignedIn: true,
            resolvesConnection: true,
            buildsPaths,
            cancellationToken
        );

    private async ValueTask AssertRedirectsToTheLoginAsync(
        Func<InteractiveSecurityEndpointHandler, HttpContext, ValueTask<IResult>> call,
        CancellationToken cancellationToken
    )
    {
        var result = await CallAsync(
            call,
            [CreateFactor("totp", readsState: false)],
            query: "",
            isSignedIn: false,
            resolvesConnection: null,
            buildsPaths: true,
            cancellationToken
        );

        AssertRedirects("/acme/account/login?ReturnUrl=%2Facme%2Faccount%2Fsecurity", result);
    }

    private static async ValueTask<string> ReadHtmlAsync(
        IResult result,
        CancellationToken cancellationToken
    )
    {
        Assert.IsType<InteractiveHtmlResult>(result);
        await using var body = new MemoryStream();
        var httpContext = new DefaultHttpContext
        {
            Response = { Body = body },
            RequestAborted = cancellationToken,
        };
        await result.ExecuteAsync(httpContext);
        return SecureEncoding.UTF8.GetString(body.ToArray());
    }

    private static void AssertRedirects(string expectedUrl, IResult result)
    {
        var redirect = Assert.IsType<RedirectHttpResult>(result);
        Assert.Equal(expectedUrl, redirect.Url);
    }

    private void AssertLogsTheUnrecordedProof()
    {
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(41001, record.Id.Id);
        Assert.Equal(LogLevel.Error, record.Level);
        Logger.Collector.Clear();
    }

    private static Func<
        InteractiveSecurityEndpointHandler,
        HttpContext,
        ValueTask<IResult>
    > PostConfirm(
        string? password = null,
        string? kind = null,
        string? code = null,
        string? returnUrl = null
    ) =>
        (handler, httpContext) =>
            handler.PostConfirmAsync(httpContext, password, kind, code, returnUrl, uiLocales: null);

    private static Func<
        InteractiveSecurityEndpointHandler,
        HttpContext,
        ValueTask<IResult>
    > PostBegin(string? kind) =>
        (handler, httpContext) =>
            handler.PostBeginEnrollmentAsync(httpContext, kind, uiLocales: null);

    private static Func<
        InteractiveSecurityEndpointHandler,
        HttpContext,
        ValueTask<IResult>
    > PostEnroll(
        string? kind = "totp",
        string? flow = "flow-1",
        string? code = "123456",
        string? name = "Phone"
    ) =>
        (handler, httpContext) =>
            handler.PostConfirmEnrollmentAsync(
                httpContext,
                kind,
                flow,
                code,
                name,
                uiLocales: null
            );

    private static Func<
        InteractiveSecurityEndpointHandler,
        HttpContext,
        ValueTask<IResult>
    > PostRemove(string? credentialId) =>
        (handler, httpContext) =>
            handler.PostRemoveAsync(httpContext, credentialId, uiLocales: null);

    private static Func<
        InteractiveSecurityEndpointHandler,
        HttpContext,
        ValueTask<IResult>
    > PostRename(string? credentialId, string? name) =>
        (handler, httpContext) =>
            handler.PostRenameAsync(httpContext, credentialId, name, uiLocales: null);

    private static Func<
        InteractiveSecurityEndpointHandler,
        HttpContext,
        ValueTask<IResult>
    > GetEnroll { get; } = (handler, httpContext) => handler.GetEnrollPageAsync(httpContext);

    #endregion

    #region DescribeError Tests

    [Fact]
    public void DescribeError_EachCode_HasItsMessage()
    {
        var messages = TestLocales.Xx.Messages;
        Dictionary<string, string?> expected = new()
        {
            [""] = null,
            ["invalid_password"] = messages.InvalidPasswordError,
            ["invalid_request"] = messages.MissingFieldsError,
            ["invalid_code"] = messages.InvalidCodeError,
            ["enrollment_ended"] = messages.EnrollmentEndedError,
            ["too_many_credentials"] = messages.TooManyFactorsError,
            ["too_many_attempts"] = messages.ConfirmTooManyAttemptsError,
            ["invalid_name"] = "Xx invalid name error 64",
            ["invalid_passkey"] = messages.InvalidPasskeyError,
            ["signature_counter_not_advanced"] = messages.InvalidPasskeyError,
            ["another"] = messages.SecondFactorUnavailableError,
        };

        foreach (var (error, message) in expected)
            Assert.Equal(
                message,
                InteractiveSecurityEndpointHandler.DescribeError(error, messages)
            );
    }

    #endregion

    #region DescribeEnrollError Tests

    [Theory]
    [InlineData(null, null)]
    [InlineData("invalid_name", "Xx invalid name error 40")]
    [InlineData("enrollment_ended", "Xx enrollment ended error")]
    public void DescribeEnrollError_Code_HasItsMessage(string? error, string? expected)
    {
        var messages = TestLocales.Xx.Messages;

        var message = InteractiveSecurityEndpointHandler.DescribeEnrollError(
            error,
            messages,
            maxNameLength: 40
        );

        Assert.Equal(expected, message);
    }

    #endregion

    #region GetSecurityPageAsync Tests

    [Fact]
    public async Task GetSecurityPageAsync_WithoutASession_RedirectsToTheLogin()
    {
        await AssertRedirectsToTheLoginAsync(
            (handler, httpContext) => handler.GetSecurityPageAsync(httpContext),
            CancellationToken.None
        );
    }

    [Fact]
    public async Task GetSecurityPageAsync_SessionThatEnded_ClearsTheCookieAndRedirectsToTheLogin()
    {
        IsSessionActive = false;
        MockAuthentication
            .Setup(x =>
                x.SignOutAsync(
                    It.IsAny<HttpContext>(),
                    InteractiveAuthenticationDefaults.CookieSchemeName,
                    It.IsAny<AuthenticationProperties?>()
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable();

        var result = await CallAsync(
            (handler, httpContext) => handler.GetSecurityPageAsync(httpContext),
            [CreateFactor("totp", readsState: false)],
            query: "",
            isSignedIn: true,
            resolvesConnection: null,
            buildsPaths: true,
            CancellationToken.None
        );

        AssertRedirects("/acme/account/login?ReturnUrl=%2Facme%2Faccount%2Fsecurity", result);
    }

    [Fact]
    public async Task GetSecurityPageAsync_BackendWithoutSecondFactors_IsNotFound()
    {
        SetupCredentials(null);

        var result = await CallAsync(
            (handler, httpContext) => handler.GetSecurityPageAsync(httpContext),
            [CreateFactor("totp", readsState: false)],
            query: "",
            isSignedIn: true,
            resolvesConnection: true,
            buildsPaths: false,
            CancellationToken.None
        );

        Assert.IsType<NotFound>(result);
    }

    [Fact]
    public async Task GetSecurityPageAsync_ConnectionThatDoesNotResolve_IsNotFound()
    {
        var result = await CallAsync(
            (handler, httpContext) => handler.GetSecurityPageAsync(httpContext),
            [CreateFactor("totp", readsState: false)],
            query: "",
            isSignedIn: true,
            resolvesConnection: false,
            buildsPaths: false,
            CancellationToken.None
        );

        Assert.IsType<NotFound>(result);
    }

    [Fact]
    public async Task GetSecurityPageAsync_PrincipalWithoutAConnection_IsNotFound()
    {
        var identity = Assert.Single(Principal.Identities);
        identity.RemoveClaim(identity.FindFirst(ConnectionClaimTypes.Connection));
        MockContext.Setup(x => x.GetSubjectId(Principal)).Returns("subject-1").Verifiable();

        var result = await CallAsync(
            (handler, httpContext) => handler.GetSecurityPageAsync(httpContext),
            [CreateFactor("totp", readsState: false)],
            query: "",
            isSignedIn: true,
            resolvesConnection: null,
            buildsPaths: false,
            CancellationToken.None
        );

        Assert.IsType<NotFound>(result);
    }

    [Theory]
    [InlineData("removed", true)]
    [InlineData("another", false)]
    public async Task GetSecurityPageAsync_Status_ShowsTheMessageOfAKnownOne(
        string status,
        bool isShown
    )
    {
        SetupPage();
        SetupCredentials([]);
        MockEnroller
            .Setup(x =>
                x.CanEnrollAsync(
                    It.IsAny<InteractiveSecondFactorEnrollmentContext>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(false)
            .Verifiable();

        var result = await CallAsync(
            (handler, httpContext) => handler.GetSecurityPageAsync(httpContext),
            query: "?status=" + status
        );

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        var message = TestLocales.Xx.Messages.SecurityRemovedStatus;
        Assert.Equal(isShown, html.Contains(message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetSecurityPageAsync_Session_ListsTheFactorsAndTheKindsToAdd(bool canEnroll)
    {
        SetupPage();
        SetupEnrollerName();
        if (canEnroll)
            MockEnroller.SetupGet(x => x.RequiresScript).Returns(false).Verifiable();

        SetupCredentials([
            CreateCredential(),
            CreateCredential("test"),
            CreateCredential("unregistered"),
        ]);
        MockEnroller
            .Setup(x =>
                x.CanEnrollAsync(
                    It.Is<InteractiveSecondFactorEnrollmentContext>(context =>
                        IsEnrollmentContext(context)
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(canEnroll)
            .Verifiable();

        var result = await CallAsync(
            (handler, httpContext) => handler.GetSecurityPageAsync(httpContext),
            [
                CreateFactor("totp", readsState: false, isOrdered: true),
                CreateFactor("test", readsState: false, isOrdered: true, isNamed: true),
            ],
            query: "?status=enrolled&error=invalid_code",
            isSignedIn: true,
            resolvesConnection: true,
            buildsPaths: true,
            CancellationToken.None
        );

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        Assert.Contains("<span>Authenticator app</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span>Factor test</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span>unregistered</span>", html, StringComparison.Ordinal);
        Assert.Contains(
            TestLocales.Xx.Messages.SecurityEnrolledStatus,
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(TestLocales.Xx.Messages.InvalidCodeError, html, StringComparison.Ordinal);
        Assert.Equal(
            canEnroll,
            html.Contains("id=\"add-second-factor\"", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task GetSecurityPageAsync_AuthenticatorWithoutCodes_PointsToThem()
    {
        EnrollerKind = "recovery_code";
        SetupPage();
        SetupEnrollerName();
        MockEnroller.SetupGet(x => x.RequiresScript).Returns(false).Verifiable();
        SetupCredentials([CreateCredential()]);
        MockEnroller
            .Setup(x =>
                x.CanEnrollAsync(
                    It.Is<InteractiveSecondFactorEnrollmentContext>(context =>
                        IsEnrollmentContext(context)
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true)
            .Verifiable();

        var result = await CallAsync(
            (handler, httpContext) => handler.GetSecurityPageAsync(httpContext),
            [
                CreateFactor("totp", readsState: false, isOrdered: true, isNamed: true),
                CreateFactor("recovery_code", readsState: false, isOrdered: true),
            ],
            query: "",
            isSignedIn: true,
            resolvesConnection: true,
            buildsPaths: true,
            CancellationToken.None
        );

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        Assert.Contains("id=\"recovery-codes-missing\"", html, StringComparison.Ordinal);
    }

    #endregion

    #region GetConfirmPageAsync Tests

    [Fact]
    public async Task GetConfirmPageAsync_AccountThatCannotHoldOne_IsNotFound()
    {
        SetupCanHold(canHold: false);

        var result = await CallAsync(
            (handler, httpContext) => handler.GetConfirmPageAsync(httpContext),
            buildsPaths: false
        );

        Assert.IsType<NotFound>(result);
    }

    [Fact]
    public async Task GetConfirmPageAsync_WithoutASession_RedirectsToTheLogin()
    {
        await AssertRedirectsToTheLoginAsync(
            (handler, httpContext) => handler.GetConfirmPageAsync(httpContext),
            CancellationToken.None
        );
    }

    [Fact]
    public async Task GetConfirmPageAsync_NoProof_AsksForThePassword()
    {
        SetupPage();
        SetupReadProof();
        SetupCanHold();

        var result = await CallAsync(
            (handler, httpContext) => handler.GetConfirmPageAsync(httpContext),
            query: "?ReturnUrl=https%3A%2F%2Fevil.example&error=invalid_password"
        );

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        Assert.Contains("id=\"confirm-password\"", html, StringComparison.Ordinal);
        Assert.Contains(
            TestLocales.Xx.Messages.InvalidPasswordError,
            html,
            StringComparison.Ordinal
        );
        Assert.Contains($"value=\"{SecurityPath}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetConfirmPageAsync_CompleteProof_RedirectsToTheReturnUrl(bool hasFactor)
    {
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof(hasFactor);

        var result = await CallAsync(
            (handler, httpContext) => handler.GetConfirmPageAsync(httpContext),
            CreateFactor("totp", readsState: !hasFactor),
            query: "?ReturnUrl=%2Facme%2Faccount%2Fsecurity%2Fenroll%3Fkind%3Dtotp",
            buildsPaths: false
        );

        AssertRedirects(EnrollPath + "?kind=totp", result);
    }

    [Fact]
    public async Task GetConfirmPageAsync_AuthenticatorThatCannotComplete_ReturnsWithAnError()
    {
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof();

        var result = await CallAsync(
            (handler, httpContext) => handler.GetConfirmPageAsync(httpContext),
            CreateFactor("totp", holdsCredential: true, canComplete: false)
        );

        AssertRedirects(SecurityPath + "?error=second_factor_unavailable", result);
    }

    [Fact]
    public async Task GetConfirmPageAsync_PendingFactor_AsksForItsCodeAndOffersTheOthers()
    {
        SetupPage();
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof(pendingKind: "totp");

        var result = await CallAsync(
            (handler, httpContext) => handler.GetConfirmPageAsync(httpContext),
            [
                CreateFactor(
                    "totp",
                    holdsCredential: true,
                    canComplete: true,
                    isOrdered: true,
                    requiresScript: false
                ),
                CreateFactor(
                    "test",
                    holdsCredential: true,
                    canComplete: true,
                    isOrdered: true,
                    isNamed: true,
                    isOffered: true
                ),
            ],
            query: "",
            isSignedIn: true,
            resolvesConnection: true,
            buildsPaths: true,
            CancellationToken.None
        );

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        Assert.Contains("id=\"confirm-code\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"test\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"totp\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"confirm-password\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetConfirmPageAsync_PendingPasskey_RendersItsOptions()
    {
        SetupPage();
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof(pendingKind: "totp");
        var passkey = CreateFactor(
            "totp",
            holdsCredential: true,
            canComplete: true,
            requiresScript: true
        );
        SetupScriptOptions(passkey, "{\"challenge\":\"abc\"}");

        var result = await CallAsync(
            (handler, httpContext) => handler.GetConfirmPageAsync(httpContext),
            passkey
        );

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        Assert.Contains(
            "data-webauthn-options=\"{&quot;challenge&quot;:&quot;abc&quot;}\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "id=\"confirm-code\" type=\"submit\" disabled",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task GetConfirmPageAsync_PendingPasskeyWhoseChallengeEnded_OffersItAgain()
    {
        SetupPage();
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof(pendingKind: "totp");
        var passkey = CreateFactor(
            "totp",
            holdsCredential: true,
            canComplete: true,
            isNamed: true,
            requiresScript: true
        );
        SetupScriptOptions(passkey, null);

        var result = await CallAsync(
            (handler, httpContext) => handler.GetConfirmPageAsync(httpContext),
            passkey
        );

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        Assert.DoesNotContain("id=\"confirm-code\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("webauthn-options", html, StringComparison.Ordinal);
        Assert.Contains("value=\"totp\"", html, StringComparison.Ordinal);
    }

    private void SetupScriptOptions(Mock<IInteractiveSecondFactor> factor, string? scriptOptions) =>
        factor
            .Setup(x =>
                x.GetScriptOptionsOrDefaultAsync(
                    MockContext.Object,
                    Connection,
                    Principal,
                    "flow-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(scriptOptions)
            .Verifiable();

    #endregion

    #region PostConfirmAsync Tests

    [Fact]
    public async Task PostConfirmAsync_WithoutASession_RedirectsToTheLogin()
    {
        await AssertRedirectsToTheLoginAsync(
            PostConfirm(password: "password"),
            CancellationToken.None
        );
    }

    [Fact]
    public async Task PostConfirmAsync_RightPasswordWithoutAnAuthenticator_StartsAProof()
    {
        SetupStartProof();
        SetupReadProof();
        SetupCanHold();
        SetupPassword(isConfirmed: true);

        var result = await CallAsync(PostConfirm(password: "password"), CreateFactor("totp"));

        AssertRedirects(ConfirmForSecurity, result);
        Assert.Equal(CreateProof(), Proof);
    }

    [Fact]
    public async Task PostConfirmAsync_TheProofCannotBeStarted_LogsItAndAsksAgain()
    {
        MockProofs
            .Setup(x =>
                x.StartAsync(MockContext.Object, "session-1", false, It.IsAny<CancellationToken>())
            )
            .Throws(new InvalidOperationException("The coordination store is down."))
            .Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockTenant.SetupGet(x => x.TenantId).Returns("tenant-1").Verifiable();
        SetupReadProof();
        SetupCanHold();
        SetupPassword(isConfirmed: true);

        var result = await CallAsync(PostConfirm(password: "password"));

        AssertRedirects(ConfirmForSecurity, result);
        AssertLogsTheUnrecordedProof();
    }

    [Fact]
    public async Task PostConfirmAsync_RightPasswordWithOneAuthenticator_AsksForItAfterOneRead()
    {
        SetupStartProof();
        SetupReadProof();
        SetupUpdateProof();
        SetupLocale();
        SetupCanHold();
        SetupPassword(isConfirmed: true);
        var factor = CreateFactor("totp", holdsCredential: true, canComplete: true);
        SetupBegin(
            factor,
            InteractiveSecondFactorBeginResult.Accepted("flow-1", isDelivered: false)
        );

        var result = await CallAsync(PostConfirm(password: "password"), factor);

        AssertRedirects(ConfirmForSecurity, result);
        Assert.Equal(CreateProof(pendingKind: "totp"), Proof);
        factor.Verify(
            x =>
                x.GetStateAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ResolvedConnection>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task PostConfirmAsync_WrongPassword_StartsNoProof()
    {
        SetupNoStartedProof();
        SetupCanHold();
        SetupPassword(isConfirmed: false);

        var result = await CallAsync(PostConfirm(password: "password"));

        AssertRedirects(ConfirmForSecurity + "&error=invalid_password", result);
    }

    [Fact]
    public async Task PostConfirmAsync_NothingPosted_IsRefused()
    {
        SetupNoStartedProof();
        SetupCanHold();

        var result = await CallAsync(PostConfirm());

        AssertRedirects(ConfirmForSecurity + "&error=invalid_request", result);
    }

    [Theory]
    [InlineData("totp", null)]
    [InlineData("test", "second_factor_unavailable")]
    public async Task PostConfirmAsync_KindWithAProof_AsksForAHeldKindAlone(
        string kind,
        string? expectedError
    )
    {
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof();
        var factor = CreateFactor("totp", holdsCredential: true, canComplete: true);
        if (expectedError is null)
        {
            SetupLocale();
            SetupUpdateProof();
            SetupBegin(
                factor,
                InteractiveSecondFactorBeginResult.Accepted("flow-1", isDelivered: false)
            );
        }

        var result = await CallAsync(PostConfirm(kind: kind), factor);

        AssertRedirects(
            expectedError is null
                ? ConfirmForSecurity
                : $"{ConfirmForSecurity}&error={expectedError}",
            result
        );
        Assert.Equal(CreateProof(pendingKind: expectedError is null ? "totp" : null), Proof);
    }

    [Fact]
    public async Task PostConfirmAsync_KindThatRefusesToBegin_ShowsItsError()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();
        var factor = CreateFactor("totp", holdsCredential: true, canComplete: true);
        SetupBegin(factor, InteractiveSecondFactorBeginResult.Refused("some_error"));

        var result = await CallAsync(PostConfirm(kind: "totp"), factor);

        AssertRedirects(ConfirmForSecurity + "&error=some_error", result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostConfirmAsync_KindWithACompleteProof_AsksForNothing(bool hasFactor)
    {
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof(hasFactor);

        // The strict factor refuses to begin.
        var result = await CallAsync(
            PostConfirm(kind: "totp"),
            CreateFactor("totp", readsState: !hasFactor)
        );

        AssertRedirects(ConfirmForSecurity, result);
        Assert.Equal(CreateProof(hasFactor), Proof);
    }

    [Theory]
    [InlineData("totp", null)]
    [InlineData(null, "123456")]
    public async Task PostConfirmAsync_KindOrCodeWithoutAProof_AsksForThePassword(
        string? kind,
        string? code
    )
    {
        SetupReadProof();
        SetupCanHold();

        var result = await CallAsync(PostConfirm(kind: kind, code: code));

        AssertRedirects(ConfirmForSecurity, result);
        Assert.Null(Proof);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostConfirmAsync_Code_CompletesTheProofOnlyWhenItIsRight(bool isRight)
    {
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof(pendingKind: "totp");
        var factor = CreateFactor("totp", readsState: false);
        factor
            .Setup(x =>
                x.CompleteAsync(
                    MockContext.Object,
                    Connection,
                    Principal,
                    "flow-1",
                    It.Is<Secret<char>>(secret => SecretArguments.Reveals(secret, "123456")),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                isRight
                    ? InteractiveSecondFactorCompleteResult.Accepted(["otp", "mfa"])
                    : InteractiveSecondFactorCompleteResult.Refused("invalid_code")
            )
            .Verifiable();
        MockLimiter
            .Setup(x =>
                x.IsLimitReachedAsync(
                    MockContext.Object,
                    Connection,
                    AttemptKey,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(false)
            .Verifiable();
        MockLimiter
            .Setup(x =>
                x.RecordFailureAsync(
                    MockContext.Object,
                    Connection,
                    AttemptKey,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        if (isRight)
        {
            SetupUpdateProof();
            MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
            MockTenant.SetupGet(x => x.TenantId).Returns("tenant-1").Verifiable();
            MockEffects
                .Setup(x => x.ResetPasswordAttemptsAsync("tenant-1", "connection-1", AttemptKey))
                .Returns(ValueTask.CompletedTask)
                .Verifiable();
        }

        var result = await CallAsync(PostConfirm(code: "123456"), factor);

        AssertRedirects(
            isRight ? ConfirmForSecurity : ConfirmForSecurity + "&error=invalid_code",
            result
        );
        Assert.Equal(
            isRight ? CreateProof(hasFactor: true) : CreateProof(pendingKind: "totp"),
            Proof
        );
    }

    #endregion

    #region PostBeginEnrollmentAsync Tests

    private void SetupBeginEnrollment(InteractiveSecondFactorEnrollmentResult result) =>
        MockEnroller
            .Setup(x =>
                x.BeginAsync(
                    It.Is<InteractiveSecondFactorEnrollmentContext>(context =>
                        IsEnrollmentContext(context)
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();

    [Fact]
    public async Task PostBeginEnrollmentAsync_WithoutASession_RedirectsToTheLogin()
    {
        await AssertRedirectsToTheLoginAsync(PostBegin("totp"), CancellationToken.None);
    }

    [Fact]
    public async Task PostBeginEnrollmentAsync_Proof_RedirectsToTheEnrollment()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();
        SetupBeginEnrollment(InteractiveSecondFactorEnrollmentResult.Pending("flow-1"));

        AssertRedirects(EnrollFlow, await CallAsync(PostBegin("totp"), CreateFactor("totp")));
    }

    [Fact]
    public async Task PostBeginEnrollmentAsync_RecoveryCodes_ShowsTheCodesOnceUncached()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        SetupEnrollerName();
        MockSettings
            .Setup(x => x.GetValue(It.IsAny<SettingKey<string>>()))
            .Returns(string.Empty)
            .Verifiable();
        var mockEnvironmentType = MockRepository.Create<ITenantEnvironmentType>();
        mockEnvironmentType.SetupGet(x => x.IsProduction).Returns(true).Verifiable();
        MockEnvironments
            .Setup(x => x.GetEffectiveType(It.IsAny<IReadOnlySettingCollection>()))
            .Returns(mockEnvironmentType.Object)
            .Verifiable();
        Proof = CreateProof();
        SetupBeginEnrollment(
            InteractiveSecondFactorEnrollmentResult.Issued(
                "credential-1",
                Secret.Create("AAAA-1111\nBBBB-2222".AsSpan())
            )
        );

        var result = await CallAsync(PostBegin("totp"), CreateFactor("totp"));

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        Assert.Contains("id=\"recovery-codes-page\"", html, StringComparison.Ordinal);
        Assert.Contains("<li><code>AAAA-1111</code></li>", html, StringComparison.Ordinal);
        Assert.Contains("<li><code>BBBB-2222</code></li>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostBeginEnrollmentAsync_Refused_ReturnsWithTheError()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();
        SetupBeginEnrollment(
            InteractiveSecondFactorEnrollmentResult.Refused("too_many_credentials")
        );

        AssertRedirects(
            SecurityPath + "?error=too_many_credentials",
            await CallAsync(PostBegin("totp"), CreateFactor("totp"))
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("other")]
    public async Task PostBeginEnrollmentAsync_UnknownKind_ReturnsWithAnError(string? kind)
    {
        SetupCanHold();

        AssertRedirects(
            SecurityPath + "?error=second_factor_unavailable",
            await CallAsync(PostBegin(kind))
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostBeginEnrollmentAsync_IncompleteProof_AsksForIt(bool hasPassword)
    {
        SetupReadProof();
        SetupCanHold();
        Proof = hasPassword ? CreateProof() : null;

        var result = await CallAsync(
            PostBegin("totp"),
            CreateFactor("totp", holdsCredential: true, canComplete: true, readsState: hasPassword)
        );

        AssertRedirects(ConfirmForSecurity, result);
    }

    #endregion

    #region GetEnrollPageAsync Tests

    private void SetupSetup(InteractiveSecondFactorSetup? setup) =>
        MockEnroller
            .Setup(x =>
                x.GetSetupOrDefaultAsync(
                    It.Is<InteractiveSecondFactorEnrollmentContext>(context =>
                        IsEnrollmentContext(context)
                    ),
                    "flow-1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(setup)
            .Verifiable();

    [Fact]
    public async Task GetEnrollPageAsync_WithoutASession_RedirectsToTheLogin()
    {
        await AssertRedirectsToTheLoginAsync(GetEnroll, CancellationToken.None);
    }

    [Fact]
    public async Task GetEnrollPageAsync_PendingEnrollment_ShowsItsSetup()
    {
        SetupPage();
        SetupEnrollerName();
        MockEnroller.SetupGet(x => x.MaxNameLength).Returns(40).Verifiable();
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof();
        SetupSetup(
            new InteractiveSecondFactorSetup(
                Secret.Create("ABCD EFGH".AsSpan()),
                Secret.Create("otpauth://totp/a:b".AsSpan())
            )
        );

        var result = await CallAsync(
            GetEnroll,
            CreateFactor("totp"),
            query: "?kind=totp&flow=flow-1&error=invalid_name"
        );

        var html = await ReadHtmlAsync(result, CancellationToken.None);
        Assert.Contains("ABCD EFGH", html, StringComparison.Ordinal);
        Assert.Contains("value=\"flow-1\"", html, StringComparison.Ordinal);
        Assert.Contains("maxlength=\"40\"", html, StringComparison.Ordinal);
        Assert.Contains("Xx invalid name error 40", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetEnrollPageAsync_EnrollmentEnded_ReturnsWithAnError()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();
        SetupSetup(null);

        AssertRedirects(
            SecurityPath + "?error=enrollment_ended",
            await CallAsync(GetEnroll, CreateFactor("totp"), query: "?kind=totp&flow=flow-1")
        );
    }

    [Fact]
    public async Task GetEnrollPageAsync_NoProof_AsksForItAndReturnsToTheEnrollment()
    {
        SetupReadProof();
        SetupCanHold();

        AssertRedirects(
            ConfirmForEnroll,
            await CallAsync(GetEnroll, query: "?kind=totp&flow=flow-1")
        );
    }

    [Fact]
    public async Task GetEnrollPageAsync_UnknownKind_ReturnsWithAnError()
    {
        SetupCanHold();

        AssertRedirects(
            SecurityPath + "?error=second_factor_unavailable",
            await CallAsync(GetEnroll, query: "?kind=other&flow=flow-1")
        );
    }

    #endregion

    #region PostConfirmEnrollmentAsync Tests

    [Fact]
    public async Task PostConfirmEnrollmentAsync_WithoutASession_RedirectsToTheLogin()
    {
        await AssertRedirectsToTheLoginAsync(PostEnroll(), CancellationToken.None);
    }

    [Theory]
    [InlineData("Phone", "Phone")]
    [InlineData(" ", "Authenticator app")]
    public async Task PostConfirmEnrollmentAsync_Accepted_CountsAsTheFactorOfTheProof(
        string name,
        string expectedName
    )
    {
        SetupReadProof();
        SetupUpdateProof();
        SetupLocale();
        if (string.IsNullOrWhiteSpace(name))
            SetupEnrollerName();

        SetupCanHold();
        Proof = CreateProof();
        SetupConfirmEnrollment(
            expectedName,
            InteractiveSecondFactorEnrollmentResult.Enrolled("credential-1")
        );

        var result = await CallAsync(PostEnroll(name: name), CreateFactor("totp"));

        AssertRedirects(SecurityPath + "?status=enrolled", result);
        Assert.Equal(CreateProof(hasFactor: true), Proof);
    }

    [Fact]
    public async Task PostConfirmEnrollmentAsync_TheProofCannotBeRecorded_AnswersEnrolled()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();
        SetupConfirmEnrollment(
            "Phone",
            InteractiveSecondFactorEnrollmentResult.Enrolled("credential-1")
        );
        MockProofs
            .Setup(x =>
                x.UpdateAsync(
                    MockContext.Object,
                    "session-1",
                    It.IsAny<Func<InteractiveSessionProof, InteractiveSessionProof>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Throws(new InvalidOperationException("The coordination store is down."))
            .Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockTenant.SetupGet(x => x.TenantId).Returns("tenant-1").Verifiable();

        var result = await CallAsync(PostEnroll(), CreateFactor("totp"));

        AssertRedirects(SecurityPath + "?status=enrolled", result);
        AssertLogsTheUnrecordedProof();
    }

    [Theory]
    [InlineData("invalid_code", EnrollFlow + "&error=invalid_code")]
    [InlineData("invalid_name", EnrollFlow + "&error=invalid_name")]
    [InlineData("enrollment_ended", SecurityPath + "?error=enrollment_ended")]
    public async Task PostConfirmEnrollmentAsync_Refused_ReturnsWhereItCanGoOn(
        string error,
        string expectedUrl
    )
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();
        SetupConfirmEnrollment("Phone", InteractiveSecondFactorEnrollmentResult.Refused(error));

        var result = await CallAsync(PostEnroll(), CreateFactor("totp"));

        AssertRedirects(expectedUrl, result);
        Assert.Equal(CreateProof(), Proof);
    }

    [Fact]
    public async Task PostConfirmEnrollmentAsync_NoCode_IsRefused()
    {
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof();

        var result = await CallAsync(PostEnroll(code: null), CreateFactor("totp"));

        AssertRedirects(EnrollFlow + "&error=invalid_request", result);
    }

    [Fact]
    public async Task PostConfirmEnrollmentAsync_NoProof_AsksForItAndReturnsToTheEnrollment()
    {
        SetupReadProof();
        SetupCanHold();

        var result = await CallAsync(PostEnroll());

        AssertRedirects(ConfirmForEnroll, result);
    }

    [Theory]
    [InlineData("other", "flow-1")]
    [InlineData(null, "flow-1")]
    [InlineData("totp", null)]
    public async Task PostConfirmEnrollmentAsync_UnknownKindOrNoFlow_ReturnsWithAnError(
        string? kind,
        string? flow
    )
    {
        SetupCanHold();

        var result = await CallAsync(PostEnroll(kind, flow));

        AssertRedirects(SecurityPath + "?error=second_factor_unavailable", result);
    }

    #endregion

    #region PostRemoveAsync Tests

    [Fact]
    public async Task PostRemoveAsync_WithoutASession_RedirectsToTheLogin()
    {
        await AssertRedirectsToTheLoginAsync(PostRemove("credential-1"), CancellationToken.None);
    }

    [Fact]
    public async Task PostRemoveAsync_HeldFactor_EndsTheOtherSessions()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();
        SetupRemove(isRemoved: true);
        MockEffects
            .Setup(x =>
                x.TerminateOtherSessionsAsync(
                    MockContext.Object,
                    "subject-1",
                    "session-1",
                    SessionTerminationReasons.SecondFactorRemoved
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        AssertRedirects(
            SecurityPath + "?status=removed",
            await CallAsync(PostRemove("credential-1"), CreateFactor("totp"))
        );
    }

    [Fact]
    public async Task PostRemoveAsync_FactorAlreadyGone_EndsNoSession()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();
        SetupRemove(isRemoved: false);

        AssertRedirects(
            SecurityPath,
            await CallAsync(PostRemove("credential-1"), CreateFactor("totp"))
        );
    }

    [Fact]
    public async Task PostRemoveAsync_NoIdentifier_RemovesNothing()
    {
        SetupReadProof();
        SetupLocale();
        SetupCanHold();
        Proof = CreateProof();

        AssertRedirects(SecurityPath, await CallAsync(PostRemove(null), CreateFactor("totp")));
    }

    [Fact]
    public async Task PostRemoveAsync_NoProof_AsksForIt()
    {
        SetupReadProof();
        SetupCanHold();

        AssertRedirects(ConfirmForSecurity, await CallAsync(PostRemove("credential-1")));
    }

    #endregion

    #region PostRenameAsync Tests

    [Fact]
    public async Task PostRenameAsync_ValidName_RenamesAndRedirectsWithTheStatus()
    {
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof();
        SetupRename("Work phone", isRenamed: true);

        AssertRedirects(
            SecurityPath + "?status=renamed",
            await CallAsync(PostRename("credential-1", "  Work phone "), CreateFactor("totp"))
        );
    }

    [Fact]
    public async Task PostRenameAsync_NameTooLong_RenamesNothing()
    {
        SetupReadProof();
        SetupCanHold();
        Proof = CreateProof();
        var name = new string('a', InteractiveSecondFactorCredential.MaxNameLength + 1);

        AssertRedirects(
            SecurityPath + "?error=invalid_name",
            await CallAsync(PostRename("credential-1", name), CreateFactor("totp"))
        );
    }

    [Fact]
    public async Task PostRenameAsync_WithoutRecentProof_RedirectsToTheConfirmation()
    {
        SetupReadProof();
        SetupCanHold();

        AssertRedirects(
            ConfirmForSecurity,
            await CallAsync(PostRename("credential-1", "Work phone"))
        );
    }

    #endregion
}
