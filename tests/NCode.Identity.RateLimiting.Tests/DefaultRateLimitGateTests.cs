// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Moq;
using NCode.Identity.AspNetCore;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class DefaultRateLimitGateTests : BaseTests
{
    private const string SurfaceName = "surface";

    private Mock<IRateLimitSurfaceCatalog> MockSurfaces { get; }

    private Mock<IRequestRateLimiter> MockRateLimiter { get; }

    private Mock<IRateLimitSurface> MockSurface { get; }

    private DefaultHttpContext HttpContext { get; } = new();

    private DefaultRateLimitGate Gate { get; }

    public DefaultRateLimitGateTests()
    {
        MockSurfaces = CreateStrictMock<IRateLimitSurfaceCatalog>();
        MockRateLimiter = CreateStrictMock<IRequestRateLimiter>();
        MockSurface = CreateStrictMock<IRateLimitSurface>();
        Gate = new DefaultRateLimitGate(MockSurfaces.Object, MockRateLimiter.Object);
    }

    #region Scaffolding

    private void SetEndpoint(params object[] metadata)
    {
        var collection = new EndpointMetadataCollection(metadata);
        HttpContext.SetEndpoint(new Endpoint(null, collection, "test"));
    }

    private RateLimitScope SetupScope()
    {
        var scope = CreateStrictMock<RateLimitScope>().Object;
        MockSurfaces.Setup(x => x.Get(SurfaceName)).Returns(MockSurface.Object).Verifiable();
        MockSurface
            .Setup(x => x.GetScopeAsync(HttpContext, CancellationToken.None))
            .ReturnsAsync(scope)
            .Verifiable();
        return scope;
    }

    private void SetupDecision(RateLimitScope scope, RateLimitDecision decision) =>
        SetupDecision(scope, RateLimitStages.Request, subject: null, decision);

    private void SetupDecision(
        RateLimitScope scope,
        string stage,
        object? subject,
        RateLimitDecision decision
    ) =>
        MockRateLimiter
            .Setup(x =>
                x.AcquireAsync(
                    stage,
                    It.Is<RateLimitContext>(context =>
                        context.HttpContext == HttpContext
                        && context.Surface == SurfaceName
                        && context.Subject == subject
                    ),
                    scope,
                    CancellationToken.None
                )
            )
            .ReturnsAsync(decision)
            .Verifiable();

    #endregion

    #region InvokeAsync Tests

    [Fact]
    public async Task InvokeAsync_WithoutAnEndpoint_LetsTheRequestThroughUnjudged()
    {
        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheEndpointOptsOut_LetsTheRequestThroughUnjudged()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName), RateLimitingMetadata.Disabled);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheSurfaceGivesNoScope_LetsTheRequestThroughUncounted()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        MockSurfaces.Setup(x => x.Get(SurfaceName)).Returns(MockSurface.Object).Verifiable();
        MockSurface
            .Setup(x => x.GetScopeAsync(HttpContext, CancellationToken.None))
            .ReturnsAsync((RateLimitScope?)null)
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestStageAdmits_LetsTheRequestThrough()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        SetupDecision(scope, RateLimitDecision.Admitted);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestStageRefuses_AnswersWithTheRefusalAndTheSurfacesBody()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        var retryAfter = TimeSpan.FromSeconds(1.5);
        SetupDecision(scope, new RateLimitDecision(retryAfter));
        var body = CreateStrictMock<IResult>().Object;
        MockSurface
            .Setup(x => x.GetRefusalBody(HttpContext, retryAfter))
            .Returns(body)
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        var refusal = Assert.IsType<RateLimitRefusalResult>(result);
        Assert.Equal(retryAfter, refusal.RetryAfter);
        Assert.Same(body, refusal.Body);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheSurfaceWritesNoBody_AnswersWithAProblemDocumentThatRepeatsRetryAfter()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        var retryAfter = TimeSpan.FromSeconds(1.5);
        SetupDecision(scope, new RateLimitDecision(retryAfter));
        MockSurface
            .Setup(x => x.GetRefusalBody(HttpContext, retryAfter))
            .Returns((IResult?)null)
            .Verifiable();

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        var refusal = Assert.IsType<RateLimitRefusalResult>(result);
        var problem = Assert.IsType<ProblemHttpResult>(refusal.Body);
        var problemDetails = problem.ProblemDetails;
        Assert.Equal(StatusCodes.Status429TooManyRequests, problemDetails.Status);
        Assert.Equal(2L, problemDetails.Extensions[RetryAfterProblem.MemberName]);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheLastMetadataNamesAnotherSurface_JudgesThatSurface()
    {
        SetEndpoint(RateLimitingMetadata.Disabled, RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        SetupDecision(scope, RateLimitDecision.Admitted);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task InvokeAsync_WhenAnEarlierGateFoundNoScope_JudgesTheRequestAtTheLaterGate()
    {
        // A root group's gate runs before a child group's gate that resolves what the surface counts in, so it finds no
        // scope and leaves the request to the later gate.
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = CreateStrictMock<RateLimitScope>().Object;
        var resolved = false;
        MockSurfaces.Setup(x => x.Get(SurfaceName)).Returns(MockSurface.Object).Verifiable();
        MockSurface
            .Setup(x => x.GetScopeAsync(HttpContext, CancellationToken.None))
            .ReturnsAsync(() => resolved ? scope : null)
            .Verifiable();
        SetupDecision(scope, RateLimitDecision.Admitted);
        var first = await Gate.InvokeAsync(HttpContext, CancellationToken.None);
        resolved = true;
        var later = new DefaultRateLimitGate(MockSurfaces.Object, MockRateLimiter.Object);

        var result = await later.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(first);
        Assert.Null(result);
        MockRateLimiter.Verify(
            x =>
                x.AcquireAsync(
                    It.IsAny<string>(),
                    It.IsAny<RateLimitContext>(),
                    It.IsAny<RateLimitScope>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestWasJudged_LetsItThroughWithoutJudgingAgain()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        SetupDecision(scope, RateLimitDecision.Admitted);
        await Gate.InvokeAsync(HttpContext, CancellationToken.None);
        var second = new DefaultRateLimitGate(MockSurfaces.Object, MockRateLimiter.Object);

        var result = await second.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
        MockRateLimiter.Verify(
            x =>
                x.AcquireAsync(
                    It.IsAny<string>(),
                    It.IsAny<RateLimitContext>(),
                    It.IsAny<RateLimitScope>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestWasJudgedForAnotherSurface_JudgesItForItsEndpointsSurface()
    {
        // An error handler re-executes a request for an endpoint that names another surface.
        const string errorSurfaceName = "error-surface";
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        SetupDecision(scope, RateLimitDecision.Admitted);
        await Gate.InvokeAsync(HttpContext, CancellationToken.None);
        SetEndpoint(RateLimitingMetadata.ForSurface(errorSurfaceName));
        MockSurfaces.Setup(x => x.Get(errorSurfaceName)).Returns(MockSurface.Object).Verifiable();
        MockRateLimiter
            .Setup(x =>
                x.AcquireAsync(
                    RateLimitStages.Request,
                    It.Is<RateLimitContext>(context => context.Surface == errorSurfaceName),
                    scope,
                    CancellationToken.None
                )
            )
            .ReturnsAsync(RateLimitDecision.Admitted)
            .Verifiable(Times.Once);

        var result = await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    #endregion

    #region JudgeAsync Tests

    [Fact]
    public async Task JudgeAsync_WhenTheEndpointOptsOut_LetsTheRequestThroughUnjudged()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName), RateLimitingMetadata.Disabled);

        var result = await Gate.JudgeAsync(
            HttpContext,
            RateLimitStages.Authenticated,
            new object(),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task JudgeAsync_WhenTheStageAdmits_JudgesItWithTheSubjectAndLetsTheRequestThrough()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        var subject = new object();
        SetupDecision(scope, RateLimitStages.Authenticated, subject, RateLimitDecision.Admitted);

        var result = await Gate.JudgeAsync(
            HttpContext,
            RateLimitStages.Authenticated,
            subject,
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task JudgeAsync_WhenTheStageRefuses_AnswersWithTheRefusalAndTheSurfacesBody()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        var subject = new object();
        var retryAfter = TimeSpan.FromSeconds(7);
        var decision = new RateLimitDecision(retryAfter);
        SetupDecision(scope, RateLimitStages.Authenticated, subject, decision);
        var body = CreateStrictMock<IResult>().Object;
        MockSurface
            .Setup(x => x.GetRefusalBody(HttpContext, retryAfter))
            .Returns(body)
            .Verifiable();

        var result = await Gate.JudgeAsync(
            HttpContext,
            RateLimitStages.Authenticated,
            subject,
            CancellationToken.None
        );

        var refusal = Assert.IsType<RateLimitRefusalResult>(result);
        Assert.Equal(retryAfter, refusal.RetryAfter);
        Assert.Same(body, refusal.Body);
    }

    [Fact]
    public async Task JudgeAsync_WhenAnotherStageWasJudged_JudgesItsOwnStageOnce()
    {
        SetEndpoint(RateLimitingMetadata.ForSurface(SurfaceName));
        var scope = SetupScope();
        var subject = new object();
        SetupDecision(scope, RateLimitDecision.Admitted);
        SetupDecision(scope, RateLimitStages.Authenticated, subject, RateLimitDecision.Admitted);
        await Gate.InvokeAsync(HttpContext, CancellationToken.None);

        for (var i = 0; i < 2; ++i)
        {
            var result = await Gate.JudgeAsync(
                HttpContext,
                RateLimitStages.Authenticated,
                subject,
                CancellationToken.None
            );
            Assert.Null(result);
        }

        MockRateLimiter.Verify(
            x =>
                x.AcquireAsync(
                    RateLimitStages.Authenticated,
                    It.IsAny<RateLimitContext>(),
                    It.IsAny<RateLimitScope>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    #endregion
}
