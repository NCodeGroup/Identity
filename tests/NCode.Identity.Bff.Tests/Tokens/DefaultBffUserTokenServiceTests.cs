// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.Bff.Auditing;
using NCode.Identity.Bff.Cookies;
using NCode.Identity.Bff.Diagnostics;
using NCode.Identity.Bff.Frontends;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Bff.Tests.Coordination;
using NCode.Identity.Bff.Tests.Frontends;
using NCode.Identity.Bff.Tokens;
using NCode.Identity.OpenId;
using NCode.Identity.OpenId.Client;
using NCode.Jose;
using Xunit;

namespace NCode.Identity.Bff.Tests.Tokens;

public class DefaultBffUserTokenServiceTests : BaseTests, IAsyncLifetime
{
    private static DateTimeOffset Now { get; } = new(2026, 1, 2, 5, 0, 0, TimeSpan.Zero);

    private static string Handle { get; } = new('a', 43);

    // the wall-clock time a fake-clock call may take before the test gives up
    private static TimeSpan AdvanceDeadline { get; } = TimeSpan.FromSeconds(30);

    private static BffTokenRequest UserRequest { get; } = new(BffTokenRequirementNames.User);

    private Mock<IBffSessionManager> MockManager { get; }
    private ServiceProvider CoordinationProvider { get; }
    private BffRefreshLeases RefreshLeases { get; }
    private Mock<ITokenClient> MockTokenClient { get; }
    private Mock<IBffAuditRecorder> MockRecorder { get; }
    private BffCookies Cookies { get; }
    private BffFrontendCatalog Frontends { get; }
    private BffSessionResolver Resolver { get; }
    private FakeTimeProvider TimeProvider { get; }
    private ServiceProvider MetricsProvider { get; }
    private BffMetrics Metrics { get; }
    private MetricCollector<double> RefreshCollector { get; }
    private ActivityListener Listener { get; }
    private List<Activity> StoppedRefreshes { get; } = [];
    private Activity Parent { get; }
    private DefaultBffUserTokenService Service { get; }

    public DefaultBffUserTokenServiceTests()
    {
        MockManager = CreateStrictMock<IBffSessionManager>();
        MetricsProvider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var meterFactory = MetricsProvider.GetRequiredService<IMeterFactory>();
        Metrics = new BffMetrics(meterFactory);
        RefreshCollector = new MetricCollector<double>(
            meterFactory,
            BffTelemetry.MeterName,
            BffMetrics.TokenRefreshDurationName
        );
        // The activity source is shared by every test, so only the refresh spans under this test's parent are kept.
        Parent = new Activity(nameof(DefaultBffUserTokenServiceTests)).Start();
        var parentSpanId = Parent.SpanId;
        Listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == BffTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (
                    activity.ParentSpanId != parentSpanId
                    || activity.OperationName != BffActivities.TokenRefresh
                )
                    return;

                lock (StoppedRefreshes)
                    StoppedRefreshes.Add(activity);
            },
        };
        ActivitySource.AddActivityListener(Listener);
        var timeProvider = new FakeTimeProvider(Now);
        TimeProvider = timeProvider;
        Cookies = new BffCookies(timeProvider);
        Frontends = BffTestFrontends.CreateCatalog();
        Resolver = new BffSessionResolver(MockManager.Object, Cookies, [], Frontends, timeProvider);
        CoordinationProvider = BffCoordination.CreateServiceProvider(timeProvider);
        var leases = CoordinationProvider.GetRequiredService<ILeaseService>();
        var records = CoordinationProvider.GetRequiredService<IRecordService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        RefreshLeases = new BffRefreshLeases(leases, records, hostOptions);
        MockTokenClient = CreateStrictMock<ITokenClient>();
        var mockRecorder = CreateStrictMock<IBffAuditRecorder>();
        MockRecorder = mockRecorder;
        Service = new DefaultBffUserTokenService(
            MockManager.Object,
            RefreshLeases,
            MockTokenClient.Object,
            new BffRefreshLocks(),
            Metrics,
            mockRecorder.Object,
            Frontends,
            timeProvider,
            CreateLooseMock<ILogger<DefaultBffUserTokenService>>().Object
        );
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Listener.Dispose();
            Parent.Dispose();
            RefreshCollector.Dispose();
        }

        base.Dispose(disposing);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await MetricsProvider.DisposeAsync();
        await CoordinationProvider.DisposeAsync();
    }

    private void AssertRefreshRecorded(string result, string? errorType)
    {
        var measurement = Assert.Single(RefreshCollector.GetMeasurementSnapshot());
        Assert.Equal("s", RefreshCollector.Instrument?.Unit);
        Assert.True(measurement.Value >= 0);
        Assert.Equal(result, measurement.Tags[BffMetrics.RefreshResultAttribute]);
        if (errorType is null)
            Assert.False(measurement.Tags.ContainsKey(BffMetrics.ErrorTypeAttribute));
        else
            Assert.Equal(errorType, measurement.Tags[BffMetrics.ErrorTypeAttribute]);

        var activity = Assert.Single(StoppedRefreshes);
        Assert.Equal(result, activity.GetTagItem(BffMetrics.RefreshResultAttribute));
        Assert.Equal(errorType, activity.GetTagItem(BffMetrics.ErrorTypeAttribute));
        Assert.Equal(
            errorType is null ? ActivityStatusCode.Unset : ActivityStatusCode.Error,
            activity.Status
        );
    }

    private BffRequestTokenContext CreateScope(HttpContext httpContext) =>
        new(httpContext, Frontends, Resolver, Cookies);

    private static DefaultHttpContext CreateHttpContext(BffSessionState? session)
    {
        var httpContext = new DefaultHttpContext();
        var feature = new BffRequestFeature
        {
            InitialUser = httpContext.User,
            IsResolved = true,
            Session = session,
        };
        httpContext.Features.Set(feature);
        return httpContext;
    }

    private static BffSessionState CreateState(
        string? refreshToken,
        params BffStoredAccessToken[] accessTokens
    ) =>
        new(
            Handle,
            "store-key",
            1,
            new BffSessionMetadata
            {
                Frontend = BffTestFrontends.Name,
                Authority = BffTestFrontends.Authority,
                ClientId = BffTestFrontends.ClientId,
                Issuer = "https://op.example",
                Subject = "sub-1",
                CreatedAt = Now.AddHours(-1),
                LastAccessedAt = Now.AddMinutes(-1),
                AbsoluteExpiresAt = Now.AddHours(7),
                IdleExpiresAt = Now.AddMinutes(59),
            },
            new BffSessionPayload
            {
                IdToken = "id-token",
                LogoutGuard = "guard",
                RefreshToken = refreshToken,
                DPoPJwkThumbprint = "jkt-1",
                AccessTokens = [.. accessTokens],
                Claims =
                [
                    new BffStoredClaim { Type = JoseClaimNames.Payload.Sub, Value = "sub-1" },
                ],
            }
        );

    #region GetAccessTokenAsync Tests

    [Fact]
    public async Task GetAccessTokenAsync_NoSession_ReturnsSessionRequired()
    {
        var httpContext = CreateHttpContext(null);

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(401, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.SessionRequired, result.Reason);
    }

    [Fact]
    public async Task GetAccessTokenAsync_FreshCachedToken_ReturnsToken()
    {
        var cached = new BffStoredAccessToken
        {
            Requirement = BffTokenRequirementNames.User,
            Value = "access-token",
            TokenType = "DPoP",
            ExpiresAt = Now.AddMinutes(10),
            DPoPJwkThumbprint = "jkt-1",
        };
        var httpContext = CreateHttpContext(CreateState("refresh-token", cached));

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var token = Assert.IsType<BffAccessToken>(result.Token);
        Assert.Equal("access-token", token.Value);
        Assert.Equal("DPoP", token.TokenType);
        Assert.Equal(cached.ExpiresAt, token.ExpiresAt);
        Assert.Equal("jkt-1", token.DPoPJwkThumbprint);
        // A fresh cached token is not a refresh, so nothing is measured or traced.
        Assert.Empty(RefreshCollector.GetMeasurementSnapshot());
        Assert.Empty(StoppedRefreshes);
    }

    [Fact]
    public async Task GetAccessTokenAsync_StaleTokenWithoutRefreshToken_EndsSession()
    {
        var state = CreateState(null);
        var httpContext = CreateHttpContext(state);
        MockManager
            .Setup(x =>
                x.EndAsync(
                    httpContext,
                    state.StoreKey,
                    state.Metadata,
                    BffSessionEndReasons.RefreshFailed,
                    CancellationToken.None
                )
            )
            .ReturnsAsync(true)
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(401, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.RefreshFailed, result.Reason);
        Assert.Contains(
            httpContext.Response.Headers.SetCookie,
            x => x is not null && x.Contains(BffTestFrontends.SessionCookieName)
        );
    }

    [Fact]
    public async Task GetAccessTokenAsync_WonLease_RefreshesAndWritesRotatedTokens()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupReload(state);
        const string resource = "https://api.example";
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.Is<TokenRequest>(r =>
                        r is RefreshTokenRequest
                        && ((RefreshTokenRequest)r).RefreshToken == "refresh-token"
                        && r.Resources.SequenceEqual(new[] { resource })
                        && r.Scope == "read"
                        && r.DPoPJwkThumbprint == "jkt-1"
                    ),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(
                new TokenResult(
                    new TokenResponse
                    {
                        AccessToken = "new-access",
                        TokenType = "DPoP",
                        RefreshToken = "rotated-refresh",
                        ExpiresIn = 300,
                    }
                )
                {
                    DPoPJwkThumbprint = "jkt-2",
                }
            )
            .Verifiable();
        BffSessionState? written = null;
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    state,
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    BffSessionState current,
                    Func<BffSessionState, BffSessionState?> update,
                    CancellationToken _
                ) =>
                {
                    written = update(current);
                    return ValueTask.FromResult(written);
                }
            )
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            CreateRequest(resource),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var token = Assert.IsType<BffAccessToken>(result.Token);
        Assert.Equal("new-access", token.Value);
        Assert.Equal("DPoP", token.TokenType);
        Assert.Equal(Now.AddSeconds(300), token.ExpiresAt);
        Assert.Equal("jkt-2", token.DPoPJwkThumbprint);
        Assert.NotNull(written);
        Assert.Equal("rotated-refresh", written.Payload.RefreshToken);
        var entry = Assert.Single(written.Payload.AccessTokens);
        Assert.Equal(BffTokenRequirementNames.User, entry.Requirement);
        Assert.Equal(resource, entry.Resource);
        Assert.Equal("read", entry.Scope);
        AssertRefreshRecorded(BffMetrics.RefreshedResult, errorType: null);
    }

    [Fact]
    public async Task GetAccessTokenAsync_CallerCancelsAfterWinningLease_StillWritesRotatedTokens()
    {
        using var cts = new CancellationTokenSource();
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        MockManager
            .Setup(x => x.LoadAsync(Handle, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state)
            .Verifiable();
        const string resource = "https://api.example";
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.Is<TokenRequest>(r =>
                        r is RefreshTokenRequest
                        && ((RefreshTokenRequest)r).RefreshToken == "refresh-token"
                        && r.Resources.SequenceEqual(new[] { resource })
                        && r.Scope == "read"
                        && r.DPoPJwkThumbprint == "jkt-1"
                    ),
                    CancellationToken.None
                )
            )
            .Callback(() => cts.Cancel())
            .ReturnsAsync(
                new TokenResult(
                    new TokenResponse
                    {
                        AccessToken = "new-access",
                        TokenType = "DPoP",
                        RefreshToken = "rotated-refresh",
                        ExpiresIn = 300,
                    }
                )
                {
                    DPoPJwkThumbprint = "jkt-2",
                }
            )
            .Verifiable();
        BffSessionState? written = null;
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    state,
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    BffSessionState current,
                    Func<BffSessionState, BffSessionState?> update,
                    CancellationToken _
                ) =>
                {
                    written = update(current);
                    return ValueTask.FromResult(written);
                }
            )
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            CreateRequest(resource),
            cts.Token
        );

        Assert.True(cts.IsCancellationRequested);
        Assert.True(result.IsSuccess);
        var token = Assert.IsType<BffAccessToken>(result.Token);
        Assert.Equal("new-access", token.Value);
        Assert.NotNull(written);
        Assert.Equal("rotated-refresh", written.Payload.RefreshToken);
    }

    [Fact]
    public async Task GetAccessTokenAsync_WriteMergedOntoNewerVersion_KeepsNewerRefreshToken()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupReload(state);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<RefreshTokenRequest>(),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(
                new TokenResult(
                    new TokenResponse
                    {
                        AccessToken = "new-access",
                        TokenType = "Bearer",
                        RefreshToken = "rotated-refresh",
                        ExpiresIn = 300,
                    }
                )
            )
            .Verifiable();
        var newer = CreateState("newer-refresh") with { Version = 2 };
        BffSessionState? written = null;
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    state,
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    BffSessionState _,
                    Func<BffSessionState, BffSessionState?> update,
                    CancellationToken _
                ) =>
                {
                    written = update(newer);
                    return ValueTask.FromResult(written);
                }
            )
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.NotNull(written);
        Assert.Equal("newer-refresh", written.Payload.RefreshToken);
        Assert.Single(written.Payload.AccessTokens);
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshOutlastsTheLease_LeaseIsFreeAfterwards()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupReload(state);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<RefreshTokenRequest>(),
                    CancellationToken.None
                )
            )
            .Returns(() =>
            {
                TimeProvider.Advance(TimeSpan.FromSeconds(41));
                var response = new TokenResponse
                {
                    AccessToken = "new-access",
                    TokenType = "Bearer",
                    ExpiresIn = 300,
                };
                return ValueTask.FromResult(new TokenResult(response));
            })
            .Verifiable();
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    state,
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    BffSessionState current,
                    Func<BffSessionState, BffSessionState?> update,
                    CancellationToken _
                ) => ValueTask.FromResult(update(current))
            )
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        // the lease expired during the refresh, so the next holder takes it
        var duration = TimeSpan.FromMinutes(1);
        var next = await RefreshLeases.TryAcquireAsync(
            "store-key",
            "refresh-token",
            duration,
            CancellationToken.None
        );
        Assert.NotNull(next);
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshWithoutTokenType_ReturnsBearerToken()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupReload(state);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(
                new TokenResult(new TokenResponse { AccessToken = "new-access", ExpiresIn = 300 })
            )
            .Verifiable();
        BffSessionState? written = null;
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    state,
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    BffSessionState current,
                    Func<BffSessionState, BffSessionState?> update,
                    CancellationToken _
                ) =>
                {
                    written = update(current);
                    return ValueTask.FromResult(written);
                }
            )
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        var token = Assert.IsType<BffAccessToken>(result.Token);
        Assert.Equal(OpenIdProtocol.TokenTypes.Bearer, token.TokenType);
        var stored = Assert.Single(Assert.IsType<BffSessionState>(written).Payload.AccessTokens);
        Assert.Equal(OpenIdProtocol.TokenTypes.Bearer, stored.TokenType);
    }

    [Fact]
    public async Task GetAccessTokenAsync_LeaseReleaseFails_ReturnsTheRefreshedToken()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupReload(state);
        var response = new TokenResponse
        {
            AccessToken = "new-access",
            TokenType = "DPoP",
            RefreshToken = "rotated-refresh",
            ExpiresIn = 300,
        };
        var tokenResult = new TokenResult(response);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(tokenResult)
            .Verifiable();
        BffSessionState? written = null;
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    state,
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    BffSessionState current,
                    Func<BffSessionState, BffSessionState?> update,
                    CancellationToken _
                ) =>
                {
                    written = update(current);
                    return ValueTask.FromResult(written);
                }
            )
            .Verifiable();
        var service = CreateServiceWithFailingRelease();

        var result = await service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var token = Assert.IsType<BffAccessToken>(result.Token);
        Assert.Equal("new-access", token.Value);
        AssertRefreshRecorded(BffMetrics.RefreshedResult, errorType: null);
    }

    [Fact]
    public async Task GetAccessTokenAsync_WriteBackAndLeaseReleaseFail_ThrowsTheWriteBackFailure()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupReload(state);
        var response = new TokenResponse
        {
            AccessToken = "new-access",
            TokenType = "DPoP",
            RefreshToken = "rotated-refresh",
            ExpiresIn = 300,
        };
        var tokenResult = new TokenResult(response);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(tokenResult)
            .Verifiable();
        var writeBackFailure = new BffStoreUnavailableException("The write-back failed.");
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    state,
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(() => ValueTask.FromException<BffSessionState?>(writeBackFailure))
            .Verifiable();
        var service = CreateServiceWithFailingRelease();

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await service.GetAccessTokenAsync(
                CreateScope(httpContext),
                UserRequest,
                CancellationToken.None
            )
        );

        Assert.Same(writeBackFailure, exception);
    }

    [Fact]
    public async Task GetAccessTokenAsync_SessionGoneOnReload_ReturnsSessionRequired()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        MockManager
            .Setup(x => x.LoadAsync(Handle, CancellationToken.None))
            .ReturnsAsync((BffSessionState?)null)
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(401, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.SessionRequired, result.Reason);
    }

    [Fact]
    public async Task GetAccessTokenAsync_LostLeaseThenFreshToken_ReturnsTokenWithoutRefreshing()
    {
        var service = CreateWaitingService();
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        var fresh = CreateState(
            "refresh-token",
            new BffStoredAccessToken
            {
                Requirement = BffTokenRequirementNames.User,
                Value = "winner-access",
                TokenType = "Bearer",
                ExpiresAt = Now.AddHours(1),
            }
        );
        MockManager
            .SetupSequence(x => x.LoadAsync(Handle, CancellationToken.None))
            .ReturnsAsync(state)
            .ReturnsAsync(fresh);
        await HoldLeaseElsewhereAsync(CancellationToken.None);

        var result = await AdvanceUntilCompletedAsync(
            service.GetAccessTokenAsync(
                CreateScope(httpContext),
                UserRequest,
                CancellationToken.None
            ),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var token = Assert.IsType<BffAccessToken>(result.Token);
        Assert.Equal("winner-access", token.Value);
        MockTokenClient.Verify(
            x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        AssertRefreshRecorded(BffMetrics.JoinedResult, errorType: null);
    }

    [Fact]
    public async Task GetAccessTokenAsync_LostLeaseThenChangedRefreshToken_RefreshesWithNewToken()
    {
        // the default lease outlasts the advancing clock
        var service = Service;
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        var changed = CreateState("changed-refresh");
        var loads = 0;
        MockManager
            .Setup(x => x.LoadAsync(Handle, CancellationToken.None))
            .Returns(() => ValueTask.FromResult<BffSessionState?>(++loads == 1 ? state : changed))
            .Verifiable(Times.Exactly(3));
        await HoldLeaseElsewhereAsync(CancellationToken.None);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.Is<TokenRequest>(r =>
                        r is RefreshTokenRequest
                        && ((RefreshTokenRequest)r).RefreshToken == "changed-refresh"
                    ),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(
                new TokenResult(
                    new TokenResponse
                    {
                        AccessToken = "new-access",
                        TokenType = "Bearer",
                        ExpiresIn = 300,
                    }
                )
            )
            .Verifiable();
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    changed,
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    BffSessionState current,
                    Func<BffSessionState, BffSessionState?> update,
                    CancellationToken _
                ) => ValueTask.FromResult(update(current))
            )
            .Verifiable();

        var result = await AdvanceUntilCompletedAsync(
            service.GetAccessTokenAsync(
                CreateScope(httpContext),
                UserRequest,
                CancellationToken.None
            ),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var token = Assert.IsType<BffAccessToken>(result.Token);
        Assert.Equal("new-access", token.Value);
    }

    [Fact]
    public async Task GetAccessTokenAsync_LeaseStaysHeld_ReturnsRefreshWaitTimeout()
    {
        var service = CreateWaitingService();
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        MockManager
            .Setup(x => x.LoadAsync(Handle, CancellationToken.None))
            .ReturnsAsync(state)
            .Verifiable();
        await HoldLeaseElsewhereAsync(CancellationToken.None);

        var result = await AdvanceUntilCompletedAsync(
            service.GetAccessTokenAsync(
                CreateScope(httpContext),
                UserRequest,
                CancellationToken.None
            ),
            CancellationToken.None
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(503, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.RefreshWaitTimeout, result.Reason);
        MockTokenClient.Verify(
            x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        AssertRefreshRecorded(BffMetrics.FailedResult, BffTokenFailureReasons.RefreshWaitTimeout);
    }

    [Fact]
    public async Task GetAccessTokenAsync_FenceAdmittedAGreaterToken_ReturnsRefreshWaitTimeout()
    {
        var service = CreateWaitingService();
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        MockManager
            .Setup(x => x.LoadAsync(Handle, CancellationToken.None))
            .ReturnsAsync(state)
            .Verifiable(Times.AtLeastOnce);
        var keyspace = BffCoordination.Keyspace;
        var fenceKey = keyspace.CreateKey(
            "refresh-fence",
            "store-key",
            BffKeyDerivation.Fingerprint("refresh-token")
        );
        var fence = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(fence, long.MaxValue);
        var records = CoordinationProvider.GetRequiredService<IRecordService>();
        var created = await records.CreateAsync(
            fenceKey,
            fence,
            RecordLifetime.ForTimeToLive(new TimeToLive(TimeSpan.FromMinutes(5))),
            null,
            CancellationToken.None
        );
        Assert.True(created.IsWritten);

        var result = await AdvanceUntilCompletedAsync(
            service.GetAccessTokenAsync(
                CreateScope(httpContext),
                UserRequest,
                CancellationToken.None
            ),
            CancellationToken.None
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(503, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.RefreshWaitTimeout, result.Reason);
        MockTokenClient.Verify(
            x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task GetAccessTokenAsync_InvalidGrant_EndsSessionAndReturnsRefreshFailed()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupFailedRefresh(state, httpContext, OpenIdProtocol.ErrorCodes.InvalidGrant);
        MockManager
            .Setup(x =>
                x.EndAsync(
                    httpContext,
                    state.StoreKey,
                    state.Metadata,
                    BffSessionEndReasons.RefreshFailed,
                    CancellationToken.None
                )
            )
            .ReturnsAsync(true)
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(401, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.RefreshFailed, result.Reason);
        Assert.Contains(
            httpContext.Response.Headers.SetCookie,
            x => x is not null && x.Contains(BffTestFrontends.SessionCookieName)
        );
        AssertRefreshRecorded(BffMetrics.FailedResult, BffTokenFailureReasons.RefreshFailed);
    }

    [Fact]
    public async Task GetAccessTokenAsync_OtherOAuthError_ReturnsProviderError()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupFailedRefresh(state, httpContext, OpenIdProtocol.ErrorCodes.InvalidScope);

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(502, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.ProviderError, result.Reason);
    }

    [Fact]
    public async Task GetAccessTokenAsync_HttpRequestException_ReturnsProviderUnavailable() =>
        await AssertProviderUnavailableAsync(
            new HttpRequestException("down"),
            CancellationToken.None
        );

    [Fact]
    public async Task GetAccessTokenAsync_OpenIdProviderException_ReturnsProviderUnavailable() =>
        await AssertProviderUnavailableAsync(
            new OpenIdProviderException("bad metadata"),
            CancellationToken.None
        );

    [Fact]
    public async Task GetAccessTokenAsync_TimeoutWithoutCallerCancellation_ReturnsProviderUnavailable() =>
        await AssertProviderUnavailableAsync(
            new TaskCanceledException("timed out"),
            CancellationToken.None
        );

    [Fact]
    public async Task GetAccessTokenAsync_SuccessWithoutAccessToken_ReturnsProviderError()
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupReload(state);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(new TokenResult(new TokenResponse { TokenType = "Bearer" }))
            .Verifiable();
        MockRecorder
            .Setup(x =>
                x.TokenRefreshFailedAsync(
                    httpContext,
                    "sub-1",
                    BffTokenFailureReasons.ProviderError,
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            CancellationToken.None
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(502, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.ProviderError, result.Reason);
    }

    private async ValueTask AssertProviderUnavailableAsync(
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        var state = CreateState("refresh-token");
        var httpContext = CreateHttpContext(state);
        SetupReload(state);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    CancellationToken.None
                )
            )
            .ThrowsAsync(exception)
            .Verifiable();
        MockRecorder
            .Setup(x =>
                x.TokenRefreshFailedAsync(
                    httpContext,
                    "sub-1",
                    BffTokenFailureReasons.ProviderUnavailable,
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.GetAccessTokenAsync(
            CreateScope(httpContext),
            UserRequest,
            cancellationToken
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(503, result.StatusCode);
        Assert.Equal(BffTokenFailureReasons.ProviderUnavailable, result.Reason);
    }

    private void SetupFailedRefresh(BffSessionState state, HttpContext httpContext, string error)
    {
        SetupReload(state);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    CancellationToken.None
                )
            )
            .ReturnsAsync(new TokenResult(new ProtocolError(error, 400)))
            .Verifiable();
        MockRecorder
            .Setup(x =>
                x.TokenRefreshFailedAsync(httpContext, "sub-1", error, CancellationToken.None)
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
    }

    [Fact]
    public async Task GetAccessTokenAsync_TwoNodesRefreshConcurrently_PresentsTheRefreshTokenOnce()
    {
        var current = CreateState("refresh-token");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TokenResponse
        {
            AccessToken = "new-access",
            TokenType = "Bearer",
            RefreshToken = "rotated",
            ExpiresIn = 300,
        };
        MockManager
            .Setup(x => x.LoadAsync(Handle, CancellationToken.None))
            .Returns(
                async (string _, CancellationToken cancellationToken) =>
                {
                    // The winner reads no session after it writes, so this read is the loser's poll. It is a late one,
                    // as on a busy machine, and the clock must stand still until it ends.
                    if (current.Payload.RefreshToken == "rotated")
                        await AssertClockStandsStillAsync(cancellationToken);

                    return current;
                }
            )
            .Verifiable(Times.AtLeastOnce);
        MockTokenClient
            .Setup(x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<RefreshTokenRequest>(),
                    CancellationToken.None
                )
            )
            .Returns(async () =>
            {
                entered.SetResult();
                await gate.Task;
                return new TokenResult(response);
            })
            .Verifiable(Times.Once);
        MockManager
            .Setup(x =>
                x.UpdateAsync(
                    It.IsAny<BffSessionState>(),
                    It.IsAny<Func<BffSessionState, BffSessionState?>>(),
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    BffSessionState state,
                    Func<BffSessionState, BffSessionState?> update,
                    CancellationToken _
                ) =>
                {
                    current = update(state) ?? current;
                    return ValueTask.FromResult<BffSessionState?>(current);
                }
            )
            .Verifiable(Times.AtLeastOnce);
        var firstContext = CreateHttpContext(current);
        var secondContext = CreateHttpContext(current);
        var firstScope = CreateScope(firstContext);
        var secondScope = CreateScope(secondContext);
        var other = CreateNode();

        var firstCall = Service.GetAccessTokenAsync(
            firstScope,
            UserRequest,
            CancellationToken.None
        );
        var secondCall = other.GetAccessTokenAsync(
            secondScope,
            UserRequest,
            CancellationToken.None
        );

        // The winner presents the token and finishes without the fake clock moving, so the lease it holds cannot expire
        // while it works; only the loser waits on the clock, and it starts moving once the winner is done.
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        gate.SetResult();
        var firstTask = firstCall.AsTask();
        var secondTask = secondCall.AsTask();
        await Task.WhenAny(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(30));
        var firstPending = new ValueTask<BffTokenResult>(firstTask);
        var first = await AdvanceUntilCompletedAsync(firstPending, CancellationToken.None);
        var secondPending = new ValueTask<BffTokenResult>(secondTask);
        var second = await AdvanceUntilCompletedAsync(secondPending, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        MockTokenClient.Verify(
            x =>
                x.RequestTokenAsync(
                    It.IsAny<ClientRegistration>(),
                    It.IsAny<TokenRequest>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    // a clock that moves fires the timer, and the bounded wait is how long a running clock gets to show itself
    private async ValueTask AssertClockStandsStillAsync(CancellationToken cancellationToken)
    {
        var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var timer = TimeProvider.CreateTimer(
            _ => moved.TrySetResult(),
            null,
            TimeSpan.FromMilliseconds(1),
            Timeout.InfiniteTimeSpan
        );
        var wait = moved.Task.WaitAsync(TimeSpan.FromMilliseconds(250), cancellationToken);
        await Assert.ThrowsAsync<TimeoutException>(() => wait);
    }

    // another node holds the lease on the session's refresh token for longer than any test waits
    private async ValueTask HoldLeaseElsewhereAsync(CancellationToken cancellationToken)
    {
        var duration = TimeSpan.FromMinutes(5);
        var hold = await RefreshLeases.TryAcquireAsync(
            "store-key",
            "refresh-token",
            duration,
            cancellationToken
        );
        Assert.NotNull(hold);
    }

    // a service whose refresh lease can be taken and renewed but never released
    private DefaultBffUserTokenService CreateServiceWithFailingRelease()
    {
        var inner = CoordinationProvider.GetRequiredService<ILeaseService>();
        var mockLeases = CreateStrictMock<ILeaseService>();
        mockLeases
            .Setup(x =>
                x.TryAcquireAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<LeaseTerms>(),
                    null,
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    CoordinationKey key,
                    LeaseTerms terms,
                    OperationOptions? options,
                    CancellationToken token
                ) => inner.TryAcquireAsync(key, terms, options, token)
            )
            .Verifiable();
        mockLeases
            .Setup(x =>
                x.RenewAsync(
                    It.IsAny<LeaseGrant>(),
                    It.IsAny<TimeToLive>(),
                    null,
                    CancellationToken.None
                )
            )
            .Returns(
                (
                    LeaseGrant grant,
                    TimeToLive timeToLive,
                    OperationOptions? options,
                    CancellationToken token
                ) => inner.RenewAsync(grant, timeToLive, options, token)
            )
            .Verifiable();
        mockLeases
            .Setup(x => x.ReleaseAsync(It.IsAny<LeaseGrant>(), null, CancellationToken.None))
            .Returns(() =>
                ValueTask.FromException<bool>(
                    new CoordinationException(
                        CoordinationErrorCodes.Unavailable,
                        false,
                        "Unavailable."
                    )
                )
            )
            .Verifiable();
        var records = CoordinationProvider.GetRequiredService<IRecordService>();
        var leases = new BffRefreshLeases(
            mockLeases.Object,
            records,
            BffCoordination.CreateHostOptions()
        );
        return new DefaultBffUserTokenService(
            MockManager.Object,
            leases,
            MockTokenClient.Object,
            new BffRefreshLocks(),
            Metrics,
            MockRecorder.Object,
            Frontends,
            TimeProvider,
            CreateLooseMock<ILogger<DefaultBffUserTokenService>>().Object
        );
    }

    // a service with its own local locks acts as another node over the same coordination provider
    private DefaultBffUserTokenService CreateNode()
    {
        var refreshLocks = new BffRefreshLocks();
        var logger = CreateLooseMock<ILogger<DefaultBffUserTokenService>>().Object;
        return new DefaultBffUserTokenService(
            MockManager.Object,
            RefreshLeases,
            MockTokenClient.Object,
            refreshLocks,
            Metrics,
            MockRecorder.Object,
            Frontends,
            TimeProvider,
            logger
        );
    }

    private static BffTokenRequest CreateRequest(string resource) =>
        new(BffTokenRequirementNames.User) { Resource = resource, Scope = "read" };

    // The backoff waits on the fake clock: advance it in small steps until the call completes. The continuations run on
    // the thread pool, so a step count says nothing about progress; a wall-clock deadline turns a call that never
    // completes into a failure instead of a hung test run.
    private async ValueTask<BffTokenResult> AdvanceUntilCompletedAsync(
        ValueTask<BffTokenResult> call,
        CancellationToken cancellationToken
    )
    {
        var task = call.AsTask();
        var started = Stopwatch.GetTimestamp();
        while (!task.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Stopwatch.GetElapsedTime(started) > AdvanceDeadline)
                Assert.Fail($"The call did not complete within {AdvanceDeadline}.");

            TimeProvider.Advance(TimeSpan.FromMilliseconds(10));
            await Task.Yield();
        }

        return await task;
    }

    private DefaultBffUserTokenService CreateWaitingService()
    {
        var frontends = BffTestFrontends.CreateCatalog(
            BffTestFrontends.CreateBffOptions(x =>
                x.Tokens.RefreshLeaseDuration = TimeSpan.FromMilliseconds(400)
            )
        );
        var timeProvider = TimeProvider;
        return new DefaultBffUserTokenService(
            MockManager.Object,
            RefreshLeases,
            MockTokenClient.Object,
            new BffRefreshLocks(),
            Metrics,
            MockRecorder.Object,
            frontends,
            timeProvider,
            CreateLooseMock<ILogger<DefaultBffUserTokenService>>().Object
        );
    }

    private void SetupReload(BffSessionState state) =>
        MockManager
            .Setup(x => x.LoadAsync(Handle, CancellationToken.None))
            .ReturnsAsync(state)
            .Verifiable();

    #endregion
}
