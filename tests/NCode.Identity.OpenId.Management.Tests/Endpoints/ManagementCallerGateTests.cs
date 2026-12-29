// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.GlobalDirectory;
using NCode.Identity.OpenId.Management.ControlPlane;
using NCode.Identity.OpenId.Management.RateLimiting;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.RateLimiting;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Management.Endpoints;

public sealed class ManagementCallerGateTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    public void Dispose() => MockRepository.Verify();

    private Mock<IOpenIdContextFactory> MockContextFactory { get; }

    private Mock<IMediator> MockMediator { get; }

    private Mock<IManagementTokenValidator> MockTokenValidator { get; }

    private Mock<IControlPlaneAuthority> MockControlPlaneAuthority { get; }

    private Mock<IClientPrincipalResolver> MockClientPrincipalResolver { get; }

    private Mock<IRequestRateLimiter> MockRateLimiter { get; }

    private Mock<IHostRateLimitScopeProvider> MockHostScopes { get; }

    private RateLimitScope Scope { get; }

    private DefaultHttpContext HttpContext { get; } = new();

    private ManagementCallerGate Gate { get; }

    public ManagementCallerGateTests()
    {
        MockContextFactory = MockRepository.Create<IOpenIdContextFactory>();
        MockMediator = MockRepository.Create<IMediator>();
        MockTokenValidator = MockRepository.Create<IManagementTokenValidator>();
        MockControlPlaneAuthority = MockRepository.Create<IControlPlaneAuthority>();
        MockClientPrincipalResolver = MockRepository.Create<IClientPrincipalResolver>();
        MockRateLimiter = MockRepository.Create<IRequestRateLimiter>();
        MockHostScopes = MockRepository.Create<IHostRateLimitScopeProvider>();
        Scope = MockRepository.Create<RateLimitScope>().Object;

        Gate = new ManagementCallerGate(
            MockContextFactory.Object,
            MockMediator.Object,
            MockTokenValidator.Object,
            MockControlPlaneAuthority.Object,
            MockClientPrincipalResolver.Object,
            MockRateLimiter.Object,
            MockHostScopes.Object
        );
    }

    private void SetupDecision(RateLimitDecision decision)
    {
        // An authenticated caller is judged in the api surface's host scope.
        MockHostScopes
            .Setup(x => x.GetScope(ManagementRateLimits.Surface))
            .Returns(Scope)
            .Verifiable();
        MockRateLimiter
            .Setup(x =>
                x.AcquireAsync(
                    RateLimitStages.Authenticated,
                    It.IsAny<RateLimitContext>(),
                    Scope,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(decision)
            .Verifiable();
    }

    private void SetupMaterialization()
    {
        MockContextFactory
            .Setup(x =>
                x.CreateForControlPlaneAsync(
                    HttpContext,
                    MockMediator.Object,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Mock.Of<OpenIdContext>())
            .Verifiable();
    }

    private void SetupValidation(ManagementTokenValidation validation)
    {
        MockTokenValidator
            .Setup(x => x.ValidateAsync(HttpContext, It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<ManagementTokenValidation>(validation))
            .Verifiable();
    }

    #region InvokeAsync Tests

    [Fact]
    public async Task InvokeAsync_WhenTheTokenAuthenticates_SetsThePrincipalAndTheCallerFeature()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity("Bearer"));
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(RateLimitDecision.Admitted);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        Assert.Same(principal, HttpContext.User);
        Assert.Same(principal, HttpContext.Features.Get<IManagementCallerFeature>()?.Caller);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheCallerIsTheActingClient_StoresTheAnswerOnTheActorFeature()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim("sub", "principal-1"), new Claim("client_id", "client-1")],
                "Bearer"
            )
        );
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(RateLimitDecision.Admitted);
        MockControlPlaneAuthority
            .Setup(x =>
                x.GetAsync(
                    It.Is<ControlPlaneAuthorityRequest>(request =>
                        request.Subject == "principal-1"
                        && request.ClientId == "client-1"
                        && request.TeamId == null
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new ControlPlaneAuthority { PrincipalId = "principal-1", IsActingClient = true }
            )
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        Assert.True(HttpContext.Features.Get<ManagementActorFeature>()?.IsActingClient);
    }

    [Fact]
    public async Task InvokeAsync_WhenACellCallerIsTheActingClient_AnswersLocallyWithoutAskingTheControlPlane()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim("sub", "principal-1"),
                    new Claim("client_id", "client-1"),
                    new Claim(ManagementIssuerKinds.ClaimType, ManagementIssuerKinds.Cell),
                ],
                "DPoP"
            )
        );
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(RateLimitDecision.Admitted);
        MockClientPrincipalResolver
            .Setup(x =>
                x.GetActingClientOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    principal,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new PersistedClientBuilder { ClientId = "client-1" }.Build())
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        Assert.True(HttpContext.Features.Get<ManagementActorFeature>()?.IsActingClient);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheCallerIsNotTheActingClient_StoresFalseOnTheActorFeature()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim("sub", "admin-1"), new Claim("client_id", "client-1")],
                "Bearer"
            )
        );
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(RateLimitDecision.Admitted);
        MockControlPlaneAuthority
            .Setup(x =>
                x.GetAsync(It.IsAny<ControlPlaneAuthorityRequest>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new ControlPlaneAuthority { PrincipalId = "admin-1" })
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        Assert.False(HttpContext.Features.Get<ManagementActorFeature>()?.IsActingClient);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheAuthorityIsUnavailable_StoresFalseAndLetsTheRequestThrough()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim("sub", "admin-1"), new Claim("client_id", "client-1")],
                "Bearer"
            )
        );
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(RateLimitDecision.Admitted);
        MockControlPlaneAuthority
            .Setup(x =>
                x.GetAsync(It.IsAny<ControlPlaneAuthorityRequest>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new DirectoryUnavailableException("The control plane is unavailable."))
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        Assert.False(HttpContext.Features.Get<ManagementActorFeature>()?.IsActingClient);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheCallerHasNoClientId_StoresFalseWithoutAskingTheAuthority()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim("sub", "admin-1")], "Bearer")
        );
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(RateLimitDecision.Admitted);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        Assert.False(HttpContext.Features.Get<ManagementActorFeature>()?.IsActingClient);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheTokenAuthenticates_ReplacesThePrincipalAnotherSchemeSet()
    {
        HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity("Cookies"));
        var principal = new ClaimsPrincipal(new ClaimsIdentity("Bearer"));
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(RateLimitDecision.Admitted);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        Assert.Same(principal, HttpContext.User);
    }

    [Fact]
    public async Task InvokeAsync_WithoutAValidToken_AnswersAuthenticationRequired()
    {
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Unauthenticated);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, problem.StatusCode);
        string[] expectedChallenges = ["Bearer", "DPoP"];
        Assert.Equal(expectedChallenges, HttpContext.Response.Headers.WWWAuthenticate.ToArray());
        Assert.Null(HttpContext.Features.Get<IManagementCallerFeature>());
    }

    [Fact]
    public async Task InvokeAsync_WithoutAValidToken_DoesNotPublishThePrincipalAnotherSchemeSet()
    {
        var other = new ClaimsPrincipal(new ClaimsIdentity("Cookies"));
        HttpContext.User = other;
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Unauthenticated);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.IsType<ProblemHttpResult>(result);
        Assert.Null(HttpContext.Features.Get<IManagementCallerFeature>());
        Assert.Null(HttpContext.Features.Get<ManagementActorFeature>());
    }

    [Fact]
    public async Task InvokeAsync_WhenTheValidatorIsUnavailable_AnswersServiceUnavailableWithRetryAfter()
    {
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Unavailable(TimeSpan.FromSeconds(30)));

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem.StatusCode);
        Assert.Equal("30", HttpContext.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task InvokeAsync_WhenTheContextCannotBeMaterialized_ReturnsItsResultWithoutValidatingTheToken()
    {
        var refusal = TypedResults.NotFound();
        MockContextFactory
            .Setup(x =>
                x.CreateForControlPlaneAsync(
                    HttpContext,
                    MockMediator.Object,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(refusal.AsException("x"))
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Same(refusal, result);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheTokenAuthenticates_JudgesTheCallerInTheApiSurfacesHostScope()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity("Bearer"));
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(RateLimitDecision.Admitted);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        MockRateLimiter.Verify(
            x =>
                x.AcquireAsync(
                    RateLimitStages.Authenticated,
                    It.Is<RateLimitContext>(context =>
                        context.HttpContext == HttpContext
                        && context.Surface == ManagementRateLimits.Surface
                        && context.Subject == principal
                    ),
                    Scope,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task InvokeAsync_WhenTheCallerIsOverItsRateLimit_AnswersTooManyRequestsWithoutAskingTheControlPlane()
    {
        // The strict control-plane mock has no setup, so asking it whether the caller is an acting client would throw.
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim("sub", "principal-1"), new Claim("client_id", "client-1")],
                "Bearer"
            )
        );
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Authenticated(principal));
        SetupDecision(new RateLimitDecision(TimeSpan.FromSeconds(7)));

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, problem.StatusCode);
        Assert.Equal("7", HttpContext.Response.Headers.RetryAfter.ToString());
        Assert.Equal("no-store", HttpContext.Response.Headers.CacheControl.ToString());
        Assert.Null(HttpContext.Features.Get<ManagementActorFeature>());
    }

    [Fact]
    public async Task InvokeAsync_WithoutAValidToken_DoesNotJudgeTheCaller()
    {
        SetupMaterialization();
        SetupValidation(ManagementTokenValidation.Unauthenticated);

        await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        MockRateLimiter.Verify(
            x =>
                x.AcquireAsync(
                    It.IsAny<string>(),
                    It.IsAny<RateLimitContext>(),
                    It.IsAny<RateLimitScope>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    #endregion
}
