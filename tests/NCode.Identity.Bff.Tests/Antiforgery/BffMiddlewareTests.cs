// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.AspNetCore;
using NCode.Identity.Bff.Antiforgery;
using NCode.Identity.Bff.Auditing;
using NCode.Identity.Bff.Cookies;
using NCode.Identity.Bff.Frontends;
using NCode.Identity.Bff.Options;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Bff.Tests.Frontends;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.Bff.Tests.Antiforgery;

public class BffMiddlewareTests : BaseTests
{
    private Mock<IBffAuditRecorder> MockRecorder { get; }
    private Mock<BffSessionResolver> MockResolver { get; }
    private Mock<IAntiforgery> MockAntiforgery { get; }
    private Mock<IRateLimitGate> MockRateLimitGate { get; }

    public BffMiddlewareTests()
    {
        MockRecorder = CreateStrictMock<IBffAuditRecorder>();
        MockAntiforgery = CreateStrictMock<IAntiforgery>();
        MockRateLimitGate = CreateStrictMock<IRateLimitGate>();

        var timeProvider = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 2, 5, 0, 0, TimeSpan.Zero)
        );
        MockResolver = CreateStrictMock<BffSessionResolver>(
            CreateStrictMock<IBffSessionManager>().Object,
            new BffCookies(timeProvider),
            Array.Empty<IBffSessionValidator>(),
            BffTestFrontends.CreateCatalog(),
            timeProvider
        );
    }

    private BffMiddleware CreateMiddleware(
        RequestDelegate next,
        BffFrontendCatalog? catalog = null
    ) =>
        new(
            next,
            catalog ?? BffTestFrontends.CreateCatalog(),
            MockResolver.Object,
            MockAntiforgery.Object,
            MockRecorder.Object
        );

    // An endpoint that opts out of rate limiting, so the strict gate mock proves that no stage of it is judged.
    private static Endpoint CreateUnlimitedEndpoint(object marker) =>
        CreateEndpoint(marker, RateLimitingMetadata.Disabled);

    private static Endpoint CreateEndpoint(params object[] metadata) =>
        new(null, new EndpointMetadataCollection(metadata), "endpoint");

    private static DefaultHttpContext CreatePageContext(string method)
    {
        var httpContext = CreateContext(guarded: false);
        httpContext.Request.Method = method;
        var endpoint = CreateUnlimitedEndpoint(new BffPageAttribute());
        httpContext.SetEndpoint(endpoint);
        return httpContext;
    }

    // A request to an API that BffApiAttribute alone marks and limits, which passes the anti-forgery checks when it
    // carries the header.
    private static DefaultHttpContext CreateLimitedContext(bool withAntiforgeryHeader)
    {
        var httpContext = CreateContext(guarded: false);
        var endpoint = CreateEndpoint(new BffApiAttribute());
        httpContext.SetEndpoint(endpoint);
        if (withAntiforgeryHeader)
        {
            httpContext.Request.Headers[BffDefaults.AntiforgeryHeaderName] =
                BffDefaults.AntiforgeryHeaderValue;
        }

        return httpContext;
    }

    // The result the rate-limit gate answers a refused request with, which the middleware executes once.
    private IResult CreateRefusal(HttpContext httpContext)
    {
        var mockRefusal = CreateStrictMock<IResult>();
        mockRefusal
            .Setup(x => x.ExecuteAsync(httpContext))
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Once);
        return mockRefusal.Object;
    }

    private void SetupAddressJudgement(HttpContext httpContext, IResult? refusal) =>
        MockRateLimitGate
            .Setup(x => x.InvokeAsync(httpContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(refusal)
            .Verifiable(Times.Once);

    private void SetupUserJudgement(
        HttpContext httpContext,
        BffSessionState session,
        IResult? refusal
    )
    {
        SetupSession(httpContext, session);
        MockRateLimitGate
            .Setup(x =>
                x.JudgeAsync(
                    httpContext,
                    RateLimitStages.Authenticated,
                    session.Metadata,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(refusal)
            .Verifiable(Times.Once);
    }

    private void SetupSession(HttpContext httpContext, BffSessionState? session) =>
        MockResolver
            .Setup(x => x.ResolveAsync(httpContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(session)
            .Verifiable();

    private static BffSessionState CreateSession()
    {
        var metadata = new BffSessionMetadata
        {
            Authority = BffTestFrontends.Authority,
            ClientId = BffTestFrontends.ClientId,
        };
        return new BffSessionState(
            new string('h', 43),
            "key",
            1,
            metadata,
            new BffSessionPayload()
        );
    }

    private static DefaultHttpContext CreateContext(bool guarded)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = new MemoryStream();
        if (guarded)
        {
            var endpoint = CreateUnlimitedEndpoint(new BffApiAttribute());
            httpContext.SetEndpoint(endpoint);
        }
        return httpContext;
    }

    private static JsonElement ReadProblem(HttpContext httpContext)
    {
        httpContext.Response.Body.Position = 0;
        return JsonSerializer.Deserialize<JsonElement>(httpContext.Response.Body);
    }

    private sealed class FakeAuthenticationFeature : IAuthenticationFeature
    {
        public PathString OriginalPath { get; set; }
        public PathString OriginalPathBase { get; set; }
    }

    #region InvokeAsync Tests

    [Fact]
    public async Task InvokeAsync_AfterAuthentication_Throws()
    {
        var httpContext = CreateContext(guarded: false);
        httpContext.Features.Set<IAuthenticationFeature>(new FakeAuthenticationFeature());
        var middleware = CreateMiddleware(_ => Task.CompletedTask);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            middleware.InvokeAsync(httpContext, MockRateLimitGate.Object)
        );
    }

    [Fact]
    public async Task InvokeAsync_WhenItRunsAgainAfterAuthenticationInTheSameRun_Throws()
    {
        // A pipeline that calls UseBff() before and after UseAuthentication() re-executes nothing.
        var httpContext = CreateContext(guarded: false);
        var inner = CreateMiddleware(_ => Task.CompletedTask);
        var outer = CreateMiddleware(context =>
        {
            context.Features.Set<IAuthenticationFeature>(new FakeAuthenticationFeature());
            return inner.InvokeAsync(context, MockRateLimitGate.Object);
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            outer.InvokeAsync(httpContext, MockRateLimitGate.Object)
        );
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestIsReExecuted_ChecksTheEndpointItRuns()
    {
        var httpContext = CreateContext(guarded: false);
        var nextCount = 0;
        var middleware = CreateMiddleware(context =>
        {
            ++nextCount;
            context.Features.Set<IAuthenticationFeature>(new FakeAuthenticationFeature());
            throw new TimeoutException();
        });
        await Assert.ThrowsAsync<TimeoutException>(() =>
            middleware.InvokeAsync(httpContext, MockRateLimitGate.Object)
        );
        httpContext.SetEndpoint(CreateUnlimitedEndpoint(new BffApiAttribute()));
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.AntiforgeryHeaderMissing,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal(1, nextCount);
        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestIsReExecutedForAnUnguardedEndpoint_RestoresTheInitialUser()
    {
        var httpContext = CreateContext(guarded: true);
        httpContext.Request.Headers[BffDefaults.AntiforgeryHeaderName] =
            BffDefaults.AntiforgeryHeaderValue;
        var initialUser = httpContext.User;
        var users = new List<ClaimsPrincipal>();
        var middleware = CreateMiddleware(context =>
        {
            users.Add(context.User);
            context.User = new ClaimsPrincipal(new ClaimsIdentity("test"));
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);
        httpContext.SetEndpoint(endpoint: null);

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal([initialUser, initialUser], users);
        Assert.Null(httpContext.Features.Get<BffRequestFeature>()?.CheckedEndpoint);
    }

    [Fact]
    public async Task InvokeAsync_GuardedWithoutHeader_Returns403AndSkipsNext()
    {
        var httpContext = CreateContext(guarded: true);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.AntiforgeryHeaderMissing,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
        Assert.Equal(
            BffProblemTypes.AntiforgeryHeaderMissing,
            ReadProblem(httpContext).GetProperty("type").GetString()
        );
    }

    [Fact]
    public async Task InvokeAsync_GuardedCrossSite_Returns403CrossSite()
    {
        var httpContext = CreateContext(guarded: true);
        httpContext.Request.Headers[BffDefaults.AntiforgeryHeaderName] =
            BffDefaults.AntiforgeryHeaderValue;
        httpContext.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.CrossSiteRequest,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
        Assert.Equal(
            BffProblemTypes.CrossSiteRequest,
            ReadProblem(httpContext).GetProperty("type").GetString()
        );
    }

    [Fact]
    public async Task InvokeAsync_SameSiteRequestFromTrustedOrigin_CallsNext()
    {
        const string origin = "https://admin.example.com";
        var httpContext = CreateContext(guarded: true);
        httpContext.Request.Headers[BffDefaults.AntiforgeryHeaderName] =
            BffDefaults.AntiforgeryHeaderValue;
        httpContext.Request.Headers["Sec-Fetch-Site"] = "same-site";
        httpContext.Request.Headers.Origin = origin;
        var nextCalled = false;
        var middleware = CreateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            BffTestFrontends.CreateCatalog(x => x.TrustedOrigins = [origin])
        );

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task InvokeAsync_SameSiteRequestWithoutAFrontend_IsRefused()
    {
        const string origin = "https://admin.example.com";
        var httpContext = CreateContext(guarded: true);
        httpContext.Request.Path = "/api";
        httpContext.Request.Headers[BffDefaults.AntiforgeryHeaderName] =
            BffDefaults.AntiforgeryHeaderValue;
        httpContext.Request.Headers["Sec-Fetch-Site"] = "same-site";
        httpContext.Request.Headers.Origin = origin;
        var catalog = BffTestFrontends.CreateCatalog(x =>
        {
            x.TrustedOrigins = [origin];
            x.Selection = new BffFrontendSelectionOptions
            {
                Rule = BffFrontendSelectorNames.Path,
                Values = ["/admin"],
            };
        });
        var nextCalled = false;
        var middleware = CreateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            catalog
        );
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.CrossSiteRequest,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_GuardedWithHeader_CallsNextAndSetsFeature()
    {
        var httpContext = CreateContext(guarded: true);
        httpContext.Request.Headers[BffDefaults.AntiforgeryHeaderName] =
            BffDefaults.AntiforgeryHeaderValue;
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
        var feature = httpContext.Features.Get<BffRequestFeature>();
        Assert.NotNull(feature);
        Assert.Same(httpContext.GetEndpoint(), feature.CheckedEndpoint);
    }

    [Fact]
    public async Task InvokeAsync_PageEndpoint_CallsNextAndSetsCheckedEndpoint()
    {
        var httpContext = CreateContext(guarded: false);
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.SetEndpoint(CreateUnlimitedEndpoint(new BffPageAttribute()));
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
        var feature = httpContext.Features.Get<BffRequestFeature>();
        Assert.NotNull(feature);
        Assert.Same(httpContext.GetEndpoint(), feature.CheckedEndpoint);
    }

    [Fact]
    public async Task InvokeAsync_HubFromForeignOrigin_Returns403CrossSite()
    {
        var httpContext = CreateContext(guarded: false);
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Headers.Origin = "https://evil.example.com";
        httpContext.SetEndpoint(CreateUnlimitedEndpoint(new BffHubAttribute()));
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.CrossSiteRequest,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
        Assert.Equal(
            BffProblemTypes.CrossSiteRequest,
            ReadProblem(httpContext).GetProperty("type").GetString()
        );
    }

    [Fact]
    public async Task InvokeAsync_HubFromPublicOrigin_CallsNextAndSetsCheckedEndpoint()
    {
        var httpContext = CreateContext(guarded: false);
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Headers.Origin = "https://app.example.com";
        httpContext.SetEndpoint(CreateUnlimitedEndpoint(new BffHubAttribute()));
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
        var feature = httpContext.Features.Get<BffRequestFeature>();
        Assert.NotNull(feature);
        Assert.Same(httpContext.GetEndpoint(), feature.CheckedEndpoint);
    }

    [Fact]
    public async Task InvokeAsync_PagePostWithoutValidToken_Returns403TokenInvalid()
    {
        var httpContext = CreatePageContext(HttpMethods.Post);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        MockResolver
            .Setup(x => x.ResolveAsync(httpContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync((BffSessionState?)null)
            .Verifiable();
        MockAntiforgery
            .Setup(x => x.IsRequestValidAsync(httpContext))
            .ReturnsAsync(false)
            .Verifiable();
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.AntiforgeryTokenInvalid,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
        Assert.Equal(
            BffProblemTypes.AntiforgeryTokenInvalid,
            ReadProblem(httpContext).GetProperty("type").GetString()
        );
    }

    [Fact]
    public async Task InvokeAsync_PagePostWithInvalidTokenException_Returns403TokenInvalid()
    {
        var httpContext = CreatePageContext(HttpMethods.Post);
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        MockResolver
            .Setup(x => x.ResolveAsync(httpContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync((BffSessionState?)null)
            .Verifiable();
        MockAntiforgery
            .Setup(x => x.IsRequestValidAsync(httpContext))
            .ThrowsAsync(new AntiforgeryValidationException("invalid"))
            .Verifiable();
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.AntiforgeryTokenInvalid,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
        Assert.Equal(
            BffProblemTypes.AntiforgeryTokenInvalid,
            ReadProblem(httpContext).GetProperty("type").GetString()
        );
    }

    [Fact]
    public async Task InvokeAsync_PagePostWithValidToken_CallsNext()
    {
        var httpContext = CreatePageContext(HttpMethods.Post);
        var original = httpContext.User;
        var principal = new ClaimsPrincipal(new ClaimsIdentity("test"));
        ClaimsPrincipal? seen = null;
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        MockResolver
            .Setup(x => x.ResolveAsync(httpContext, It.IsAny<CancellationToken>()))
            .Returns(
                (HttpContext context, CancellationToken _) =>
                {
                    var feature = context.Features.Get<BffRequestFeature>();
                    Assert.NotNull(feature);
                    feature.Principal = principal;
                    return ValueTask.FromResult<BffSessionState?>(CreateSession());
                }
            )
            .Verifiable();
        MockAntiforgery
            .Setup(x => x.IsRequestValidAsync(httpContext))
            .Returns(
                (HttpContext context) =>
                {
                    seen = context.User;
                    return Task.FromResult(true);
                }
            )
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
        Assert.Same(principal, seen);
        Assert.Same(original, httpContext.User);
    }

    [Fact]
    public async Task InvokeAsync_PagePostCrossSite_Returns403CrossSite()
    {
        var httpContext = CreatePageContext(HttpMethods.Post);
        httpContext.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.CrossSiteRequest,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
        Assert.Equal(
            BffProblemTypes.CrossSiteRequest,
            ReadProblem(httpContext).GetProperty("type").GetString()
        );
    }

    [Fact]
    public async Task InvokeAsync_PageGet_SkipsTokenValidation()
    {
        var httpContext = CreatePageContext(HttpMethods.Get);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task InvokeAsync_PagePostStoreUnavailable_Returns503()
    {
        var httpContext = CreatePageContext(HttpMethods.Post);
        var middleware = CreateMiddleware(_ => Task.CompletedTask);
        MockResolver
            .Setup(x => x.ResolveAsync(httpContext, It.IsAny<CancellationToken>()))
            .Returns(() =>
                throw new BffStoreUnavailableException("down", new InvalidOperationException())
            )
            .Verifiable();

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, httpContext.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_UnguardedEndpoint_CallsNextWithoutCheckedEndpoint()
    {
        var httpContext = CreateContext(guarded: false);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
        Assert.Null(httpContext.Features.Get<BffRequestFeature>()?.CheckedEndpoint);
    }

    [Fact]
    public async Task InvokeAsync_StoreUnavailable_Returns503()
    {
        var httpContext = CreateContext(guarded: false);
        var middleware = CreateMiddleware(_ =>
            throw new BffStoreUnavailableException("down", new InvalidOperationException())
        );

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, httpContext.Response.StatusCode);
        Assert.Equal(
            BffProblemTypes.StoreUnavailable,
            ReadProblem(httpContext).GetProperty("type").GetString()
        );
    }

    [Theory]
    [InlineData(StatusCodes.Status401Unauthorized, BffProblemTypes.SessionRequired)]
    [InlineData(StatusCodes.Status502BadGateway, BffProblemTypes.TokenUnavailable)]
    public async Task InvokeAsync_TokenUnavailable_ReturnsProblemWithStatus(
        int status,
        string expectedType
    )
    {
        var httpContext = CreateContext(guarded: false);
        var middleware = CreateMiddleware(_ =>
            throw new BffTokenUnavailableException(status, BffTokenFailureReasons.SessionRequired)
        );

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal(status, httpContext.Response.StatusCode);
        Assert.Equal(expectedType, ReadProblem(httpContext).GetProperty("type").GetString());
    }

    #endregion

    #region Rate Limit Tests

    [Fact]
    public async Task InvokeAsync_WhenTheAddressIsOverItsLimit_AnswersTheRefusalBeforeTheChecksAndTheSession()
    {
        // The strict recorder and resolver mocks have no setup, so checking the request or reading its session throws.
        var httpContext = CreateLimitedContext(withAntiforgeryHeader: false);
        var refusal = CreateRefusal(httpContext);
        SetupAddressJudgement(httpContext, refusal);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.False(nextCalled);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheChecksRefuseALimitedRequest_CountsItByItsAddressWithoutReadingItsSession()
    {
        var httpContext = CreateLimitedContext(withAntiforgeryHeader: false);
        SetupAddressJudgement(httpContext, refusal: null);
        MockRecorder
            .Setup(x =>
                x.AntiforgeryRejectedAsync(
                    httpContext,
                    BffRequestGuard.AntiforgeryHeaderMissing,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var middleware = CreateMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal(StatusCodes.Status403Forbidden, httpContext.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheUserIsOverItsLimit_AnswersTheRefusalBeforeAuthorization()
    {
        var httpContext = CreateLimitedContext(withAntiforgeryHeader: true);
        var refusal = CreateRefusal(httpContext);
        SetupAddressJudgement(httpContext, refusal: null);
        SetupUserJudgement(httpContext, CreateSession(), refusal);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.False(nextCalled);
    }

    [Fact]
    public async Task InvokeAsync_WhenBothLimitsAdmitTheRequest_CallsNext()
    {
        var httpContext = CreateLimitedContext(withAntiforgeryHeader: true);
        SetupAddressJudgement(httpContext, refusal: null);
        SetupUserJudgement(httpContext, CreateSession(), refusal: null);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task InvokeAsync_WhenALimitedRequestHasNoSession_JudgesOnlyItsAddress()
    {
        var httpContext = CreateLimitedContext(withAntiforgeryHeader: true);
        SetupAddressJudgement(httpContext, refusal: null);
        SetupSession(httpContext, session: null);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestIsReExecutedForALimitedEndpoint_JudgesItsAddress()
    {
        var httpContext = CreateContext(guarded: false);
        var nextCount = 0;
        var middleware = CreateMiddleware(context =>
        {
            ++nextCount;
            context.Features.Set<IAuthenticationFeature>(new FakeAuthenticationFeature());
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);
        httpContext.SetEndpoint(CreateEndpoint(new BffPageAttribute()));
        var refusal = CreateRefusal(httpContext);
        SetupAddressJudgement(httpContext, refusal);

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.Equal(1, nextCount);
    }

    [Fact]
    public async Task InvokeAsync_WhenALimitedEndpointIsNotGuarded_JudgesOnlyItsAddress()
    {
        // The cookie authenticates no request to such an endpoint, as to the login route, so its session is not read.
        var httpContext = CreateContext(guarded: false);
        var surface = RateLimitingMetadata.ForSurface(BffRateLimits.Surface);
        httpContext.SetEndpoint(CreateEndpoint(surface));
        SetupAddressJudgement(httpContext, refusal: null);
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task InvokeAsync_WhenAnEndpointNamesAnotherSurface_LeavesItToThatSurfacesGate()
    {
        var httpContext = CreateContext(guarded: true);
        httpContext.Request.Headers[BffDefaults.AntiforgeryHeaderName] =
            BffDefaults.AntiforgeryHeaderValue;
        var surface = RateLimitingMetadata.ForSurface(BffRateLimits.BackChannelLogoutSurface);
        httpContext.SetEndpoint(CreateEndpoint(new BffApiAttribute(), surface));
        var nextCalled = false;
        var middleware = CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, MockRateLimitGate.Object);

        Assert.True(nextCalled);
    }

    #endregion
}
