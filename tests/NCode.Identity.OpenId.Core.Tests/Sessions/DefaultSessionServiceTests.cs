// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Persistence;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Mediator;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Sessions;

public class DefaultSessionServiceTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string SubjectId = "subject-1";
    private const string SessionId = "session-id";
    private const string ClientId = "client-1";

    private static DateTimeOffset UtcNow { get; } =
        DateTimeOffset.Parse("2026-01-01T00:00:00Z", CultureInfo.InvariantCulture);

    private FakeTimeProvider TimeProvider { get; } = new(UtcNow);
    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IPersistedGrantService> MockPersistedGrantService { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<ISessionEvictionPolicy> MockEvictionPolicy { get; }
    private Mock<IAuditEventRecorder> MockAuditEventRecorder { get; }
    private Mock<IOpenIdClientResolver> MockClientResolver { get; }
    private Mock<IBackChannelLogoutNotifier> MockBackChannelLogoutNotifier { get; }
    private DefaultSessionService Service { get; }

    public DefaultSessionServiceTests()
    {
        MockCryptoService = CreateStrictMock<ICryptoService>();
        MockPersistedGrantService = CreateStrictMock<IPersistedGrantService>();
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockEvictionPolicy = CreateStrictMock<ISessionEvictionPolicy>();
        MockAuditEventRecorder = CreateStrictMock<IAuditEventRecorder>();
        MockClientResolver = CreateStrictMock<IOpenIdClientResolver>();
        MockBackChannelLogoutNotifier = CreateStrictMock<IBackChannelLogoutNotifier>();
        Service = new DefaultSessionService(
            TimeProvider,
            MockCryptoService.Object,
            MockPersistedGrantService.Object,
            new TestGrantPayloadProtector(),
            MockStoreManagerFactory.Object,
            MockEvictionPolicy.Object,
            MockAuditEventRecorder.Object,
            MockClientResolver.Object,
            MockBackChannelLogoutNotifier.Object,
            NullLogger<DefaultSessionService>.Instance
        );
    }

    #region Scaffolding

    private static PersistedGrantId CreateGrantId() =>
        new()
        {
            TenantId = TenantId,
            GrantType = OpenIdConstants.PersistedGrantTypes.Session,
            HashedKey = SessionId,
        };

    private Mock<OpenIdContext> CreateContext()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        return mockContext;
    }

    private static PersistedGrant<SessionGrant> CreateSession(
        PersistedGrantStatus status,
        IReadOnlyList<string> clientIds
    ) =>
        new()
        {
            Status = status,
            TenantId = TenantId,
            ClientId = null,
            SubjectId = SubjectId,
            SessionId = null,
            Payload = new SessionGrant
            {
                AuthTime = UtcNow,
                AuthenticationMethods = null,
                IdentityProvider = null,
                ClientIds = clientIds,
                LastActivityWhen = UtcNow,
                IdleTimeout = TimeSpan.FromHours(1),
                AbsoluteExpiresWhen = UtcNow.AddDays(30),
            },
        };

    private static PersistedGrant<SessionGrant> CreateClaimedSession(
        string sessionId,
        params string[] clientIds
    ) =>
        new()
        {
            Status = PersistedGrantStatus.Revoked,
            TenantId = TenantId,
            ClientId = null,
            SubjectId = SubjectId,
            SessionId = sessionId,
            Payload = new SessionGrant
            {
                AuthTime = UtcNow,
                ClientIds = clientIds,
                LastActivityWhen = UtcNow,
                IdleTimeout = TimeSpan.FromHours(1),
                AbsoluteExpiresWhen = UtcNow.AddDays(30),
            },
        };

    private async ValueTask<(
        string Result,
        PersistedGrant<SessionGrant> Grant,
        DateTimeOffset CreatedWhen,
        TimeSpan? Lifetime
    )> CreateSessionAsync(
        CreateSessionRequest request,
        Action<Mock<OpenIdContext>>? arrangeContext,
        CancellationToken cancellationToken
    )
    {
        var mockContext = CreateContext();
        arrangeContext?.Invoke(mockContext);
        var grantId = CreateGrantId();

        MockCryptoService
            .Setup(x => x.GenerateKey(It.IsAny<int>(), It.IsAny<BinaryTextFormat>()))
            .Returns(SessionId)
            .Verifiable();
        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(TenantId, OpenIdConstants.PersistedGrantTypes.Session, SessionId)
            )
            .Returns(grantId)
            .Verifiable();

        PersistedGrant<SessionGrant> capturedGrant = default;
        DateTimeOffset capturedCreatedWhen = default;
        TimeSpan? capturedLifetime = null;
        MockPersistedGrantService
            .Setup(x =>
                x.AddAsync(
                    mockContext.Object,
                    grantId,
                    It.IsAny<PersistedGrant<SessionGrant>>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<TimeSpan?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    PersistedGrantId _,
                    PersistedGrant<SessionGrant> grant,
                    DateTimeOffset createdWhen,
                    TimeSpan? lifetime,
                    CancellationToken _
                ) =>
                {
                    capturedGrant = grant;
                    capturedCreatedWhen = createdWhen;
                    capturedLifetime = lifetime;
                }
            )
            .ReturnsAsync("grant-public-id")
            .Verifiable();

        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSessionCreatedAsync(
                    mockContext.Object,
                    SubjectId,
                    SessionId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.CreateAsync(mockContext.Object, request, cancellationToken);

        return (result, capturedGrant, capturedCreatedWhen, capturedLifetime);
    }

    #endregion

    #region CreateAsync Tests

    [Fact]
    public async Task CreateAsync_Always_PersistsSessionGrantAndReturnsSid()
    {
        var request = new CreateSessionRequest
        {
            SubjectId = SubjectId,
            AuthTime = UtcNow,
            AuthenticationMethods = ["pwd"],
            IdentityProvider = "idp-1",
            AbsoluteLifetime = TimeSpan.FromHours(8),
            IdleTimeout = TimeSpan.FromHours(1),
        };

        var (result, capturedGrant, capturedCreatedWhen, capturedLifetime) =
            await CreateSessionAsync(request, arrangeContext: null, CancellationToken.None);

        Assert.Equal(SessionId, result);
        Assert.Equal(PersistedGrantStatus.Active, capturedGrant.Status);
        Assert.Equal(SubjectId, capturedGrant.SubjectId);
        Assert.Null(capturedGrant.ClientId);
        Assert.Equal(UtcNow, capturedGrant.Payload.AuthTime);
        Assert.Equal(new[] { "pwd" }, capturedGrant.Payload.AuthenticationMethods);
        Assert.Equal("idp-1", capturedGrant.Payload.IdentityProvider);
        Assert.Empty(capturedGrant.Payload.ClientIds);
        Assert.Equal(UtcNow.AddHours(8), capturedGrant.Payload.AbsoluteExpiresWhen);
        Assert.Equal(TimeSpan.FromHours(1), capturedGrant.Payload.IdleTimeout);
        Assert.Equal(UtcNow, capturedGrant.Payload.LastActivityWhen);
        Assert.Equal(UtcNow, capturedCreatedWhen);
        Assert.Equal(TimeSpan.FromHours(1), capturedLifetime);
    }

    [Fact]
    public async Task CreateAsync_WhenTheAbsoluteLifetimeIsShorterThanTheIdleTimeout_ExpiresAtTheAbsoluteEnd()
    {
        var request = new CreateSessionRequest
        {
            SubjectId = SubjectId,
            AuthTime = UtcNow,
            AbsoluteLifetime = TimeSpan.FromHours(1),
            IdleTimeout = TimeSpan.FromDays(3),
        };

        var (_, capturedGrant, _, capturedLifetime) = await CreateSessionAsync(
            request,
            arrangeContext: null,
            CancellationToken.None
        );

        Assert.Equal(UtcNow.AddHours(1), capturedGrant.Payload.AbsoluteExpiresWhen);
        Assert.Equal(TimeSpan.FromHours(1), capturedLifetime);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(60, 0)]
    public async Task CreateAsync_WhenALifetimeIsNotPositive_Throws(
        int absoluteSeconds,
        int idleSeconds
    )
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var request = new CreateSessionRequest
        {
            SubjectId = SubjectId,
            AuthTime = UtcNow,
            AbsoluteLifetime = TimeSpan.FromSeconds(absoluteSeconds),
            IdleTimeout = TimeSpan.FromSeconds(idleSeconds),
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await Service.CreateAsync(mockContext.Object, request, CancellationToken.None)
        );
    }

    [Fact]
    public async Task CreateAsync_WhenTheSubjectIsAtItsSessionLimit_TerminatesTheEvictedSessionOnce()
    {
        var request = new CreateSessionRequest
        {
            SubjectId = SubjectId,
            AuthTime = UtcNow,
            AbsoluteLifetime = TimeSpan.FromHours(8),
            IdleTimeout = TimeSpan.FromHours(1),
            MaxConcurrentSessions = 1,
        };

        var (result, _, _, _) = await CreateSessionAsync(
            request,
            mockContext =>
            {
                SetupSessionEnumeration(
                    mockContext,
                    CreateEnvelope("old", UtcNow.AddMinutes(-10), clientIds: ["c1"])
                );
                MockEvictionPolicy
                    .Setup(x => x.SelectSessionsToEvict(It.IsAny<IReadOnlyList<SessionInfo>>(), 1))
                    .Returns((IReadOnlyList<SessionInfo> sessions, int _) => sessions)
                    .Verifiable();
                SetupSessionGrantIds();
                SetupSessionClaim(mockContext, "old", "c1");

                var mockMediator = CreateStrictMock<IMediator>();
                mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
                mockMediator
                    .Setup(x =>
                        x.SendAsync(
                            It.Is<OnSessionTerminatedCommand>(c =>
                                c.Termination.Reason
                                    == SessionTerminationReasons.ConcurrentSessionLimit
                                && c.Termination.SessionId == "old"
                            ),
                            It.IsAny<CancellationToken>()
                        )
                    )
                    .Returns(ValueTask.CompletedTask)
                    .Verifiable();
            },
            CancellationToken.None
        );

        Assert.Equal(SessionId, result);
    }

    [Fact]
    public async Task CreateAsync_WhenAnotherCallerTerminatedTheEvictedSessionFirst_DoesNotDispatch()
    {
        var request = new CreateSessionRequest
        {
            SubjectId = SubjectId,
            AuthTime = UtcNow,
            AbsoluteLifetime = TimeSpan.FromHours(8),
            IdleTimeout = TimeSpan.FromHours(1),
            MaxConcurrentSessions = 1,
        };

        // No mediator is arranged; a strict mock would throw if the session were dispatched.
        var (result, _, _, _) = await CreateSessionAsync(
            request,
            mockContext =>
            {
                SetupSessionEnumeration(
                    mockContext,
                    CreateEnvelope("old", UtcNow.AddMinutes(-10), clientIds: ["c1"])
                );
                MockEvictionPolicy
                    .Setup(x => x.SelectSessionsToEvict(It.IsAny<IReadOnlyList<SessionInfo>>(), 1))
                    .Returns((IReadOnlyList<SessionInfo> sessions, int _) => sessions)
                    .Verifiable();
                SetupSessionGrantIds();
                SetupLostSessionClaim(mockContext, "old");
            },
            CancellationToken.None
        );

        Assert.Equal(SessionId, result);
    }

    #endregion

    #region AddClientAsync Tests

    [Fact]
    public async Task AddClientAsync_WhenTheStoredSessionDoesNotListTheClient_AddsIt()
    {
        var mockContext = CreateContext();
        var grantId = CreateGrantId();

        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(TenantId, OpenIdConstants.PersistedGrantTypes.Session, SessionId)
            )
            .Returns(grantId)
            .Verifiable();

        Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?>? captured = null;
        MockPersistedGrantService
            .Setup(x =>
                x.UpdatePayloadAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    It.IsAny<
                        Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?>
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    PersistedGrantId _,
                    Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?> update,
                    CancellationToken _
                ) => captured = update
            )
            .ReturnsAsync(true)
            .Verifiable();

        var result = await Service.AddClientAsync(
            mockContext.Object,
            SessionId,
            ClientId,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.NotNull(captured);
        var update = captured(CreateSession(PersistedGrantStatus.Active, []));
        Assert.NotNull(update);
        Assert.Equal(new[] { ClientId }, update.Value.Payload.ClientIds);
    }

    [Fact]
    public async Task AddClientAsync_WhenTheStoredSessionListsTheClient_MakesNoChange()
    {
        var mockContext = CreateContext();
        var grantId = CreateGrantId();

        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(TenantId, OpenIdConstants.PersistedGrantTypes.Session, SessionId)
            )
            .Returns(grantId)
            .Verifiable();

        Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?>? captured = null;
        MockPersistedGrantService
            .Setup(x =>
                x.UpdatePayloadAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    It.IsAny<
                        Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?>
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    PersistedGrantId _,
                    Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?> update,
                    CancellationToken _
                ) => captured = update
            )
            .ReturnsAsync(false)
            .Verifiable();

        var result = await Service.AddClientAsync(
            mockContext.Object,
            SessionId,
            ClientId,
            CancellationToken.None
        );

        Assert.False(result);
        Assert.NotNull(captured);
        var update = captured(CreateSession(PersistedGrantStatus.Active, [ClientId]));
        Assert.Null(update);
    }

    [Fact]
    public async Task AddClientAsync_WhenAConcurrentRequestAddedAnotherClient_KeepsBothClients()
    {
        var mockContext = CreateContext();
        var grantId = CreateGrantId();

        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(TenantId, OpenIdConstants.PersistedGrantTypes.Session, SessionId)
            )
            .Returns(grantId)
            .Verifiable();

        Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?>? captured = null;
        MockPersistedGrantService
            .Setup(x =>
                x.UpdatePayloadAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    It.IsAny<
                        Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?>
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    PersistedGrantId _,
                    Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?> update,
                    CancellationToken _
                ) => captured = update
            )
            .ReturnsAsync(true)
            .Verifiable();

        var result = await Service.AddClientAsync(
            mockContext.Object,
            SessionId,
            ClientId,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.NotNull(captured);
        var update = captured(CreateSession(PersistedGrantStatus.Active, ["client-b"]));
        Assert.NotNull(update);
        Assert.Equal(new[] { "client-b", ClientId }, update.Value.Payload.ClientIds);
    }

    #endregion

    #region ValidateAndTouchAsync / Revoke Tests

    private Mock<OpenIdContext> CreateContextWithMediator(out Mock<IMediator> mockMediator)
    {
        var mockContext = CreateContext();
        var mediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mediator.Object).Verifiable();
        mockMediator = mediator;
        return mockContext;
    }

    private static PersistedGrant<SessionGrant> CreateIdleSession(
        TimeSpan idleTimeout,
        DateTimeOffset lastActivityWhen
    ) =>
        new()
        {
            Status = PersistedGrantStatus.Active,
            TenantId = TenantId,
            ClientId = null,
            SubjectId = SubjectId,
            SessionId = SessionId,
            ExpiresWhen = UtcNow.AddDays(30),
            Payload = new SessionGrant
            {
                AuthTime = UtcNow,
                ClientIds = ["client-a"],
                LastActivityWhen = lastActivityWhen,
                IdleTimeout = idleTimeout,
                AbsoluteExpiresWhen = UtcNow.AddDays(30),
            },
        };

    private static void SetupTermination(Mock<IMediator> mockMediator, string reason) =>
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == reason && c.Termination.SessionId == SessionId
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private PersistedGrantId SetupGrantId()
    {
        var grantId = CreateGrantId();
        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(TenantId, OpenIdConstants.PersistedGrantTypes.Session, SessionId)
            )
            .Returns(grantId)
            .Verifiable();
        return grantId;
    }

    private PersistedGrantId SetupGetSession(
        Mock<OpenIdContext> mockContext,
        PersistedGrant<SessionGrant>? session
    )
    {
        var grantId = SetupGrantId();
        MockPersistedGrantService
            .Setup(x =>
                x.GetOrDefaultAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(session)
            .Verifiable();
        return grantId;
    }

    private void SetupClaim(
        Mock<OpenIdContext> mockContext,
        PersistedGrantId grantId,
        PersistedGrant<SessionGrant> claimed
    ) =>
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeSessionOnceAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    UtcNow,
                    It.IsAny<
                        Func<
                            PersistedGrant<SessionGrant>,
                            CancellationToken,
                            ValueTask<IReadOnlyList<IDispatchJob>>
                        >
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<PersistedGrant<SessionGrant>?>(claimed))
            .Verifiable();

    private void SetupClaim(Mock<OpenIdContext> mockContext, PersistedGrantId grantId, bool claimed)
    {
        PersistedGrant<SessionGrant>? claimedSession = claimed
            ? CreateIdleSession(TimeSpan.FromHours(1), UtcNow) with
            {
                Status = PersistedGrantStatus.Revoked,
            }
            : null;

        MockPersistedGrantService
            .Setup(x =>
                x.RevokeSessionOnceAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    UtcNow,
                    It.IsAny<
                        Func<
                            PersistedGrant<SessionGrant>,
                            CancellationToken,
                            ValueTask<IReadOnlyList<IDispatchJob>>
                        >
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<PersistedGrant<SessionGrant>?>(claimedSession))
            .Verifiable();
    }

    private void SetupTouch(
        Mock<OpenIdContext> mockContext,
        PersistedGrantId grantId,
        PersistedGrant<SessionGrant> stored,
        Action<PersistedGrantUpdate<SessionGrant>?> onTouch
    ) =>
        MockPersistedGrantService
            .Setup(x =>
                x.UpdatePayloadAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    It.IsAny<
                        Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?>
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    PersistedGrantId _,
                    Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?> update,
                    CancellationToken _
                ) => onTouch(update(stored))
            )
            .ReturnsAsync(true)
            .Verifiable();

    [Fact]
    public async Task ValidateAndTouchAsync_WhenRevoked_ReturnsFalse()
    {
        var mockContext = CreateContext();
        SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromHours(1), UtcNow) with
            {
                Status = PersistedGrantStatus.Revoked,
            }
        );

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenPastTheAbsoluteEnd_TerminatesWithAbsoluteExpiry()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var session = CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-30));
        var grantId = SetupGetSession(
            mockContext,
            session with
            {
                Status = PersistedGrantStatus.Expired,
                ExpiresWhen = UtcNow.AddMinutes(-1),
                Payload = session.Payload with { AbsoluteExpiresWhen = UtcNow.AddMinutes(-1) },
            }
        );
        SetupClaim(mockContext, grantId, claimed: true);
        SetupTermination(mockMediator, SessionTerminationReasons.AbsoluteExpiry);

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenTheGrantExpiredBeforeItsAbsoluteEnd_TerminatesWithIdleTimeout()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var session = CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-30));
        var grantId = SetupGetSession(
            mockContext,
            session with
            {
                Status = PersistedGrantStatus.Expired,
                ExpiresWhen = UtcNow.AddMinutes(-1),
                Payload = session.Payload with { AbsoluteExpiresWhen = UtcNow.AddDays(29) },
            }
        );
        SetupClaim(mockContext, grantId, claimed: true);
        SetupTermination(mockMediator, SessionTerminationReasons.IdleTimeout);

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenMissing_ReturnsFalse()
    {
        var mockContext = CreateContext();
        SetupGetSession(mockContext, session: null);

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenTheSessionGrantHasNoExpiration_Throws()
    {
        var mockContext = CreateContext();
        SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-5)) with
            {
                ExpiresWhen = null,
            }
        );

        // No UpdatePayloadAsync or RevokeSessionOnceAsync setup exists; the malformed session is neither touched nor
        // terminated.
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.ValidateAndTouchAsync(
                mockContext.Object,
                SessionId,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenIdleExpired_DispatchesTerminationAndReturnsFalse()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var grantId = SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromMinutes(30), UtcNow.AddHours(-1))
        );
        SetupClaim(mockContext, grantId, claimed: true);
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.IdleTimeout
                        && c.Termination.SessionId == SessionId
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenAnotherCallerTerminatedTheEndedSessionFirst_ReturnsFalseWithoutDispatching()
    {
        var mockContext = CreateContext();
        var grantId = SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromMinutes(30), UtcNow.AddHours(-1))
        );
        SetupClaim(mockContext, grantId, claimed: false);

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenActiveBeyondGranularity_SlidesWindow()
    {
        var mockContext = CreateContext();
        var session = CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-5));
        var grantId = SetupGetSession(mockContext, session);

        PersistedGrantUpdate<SessionGrant>? update = null;
        SetupTouch(mockContext, grantId, session, touch => update = touch);

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.NotNull(update);
        Assert.Equal(UtcNow, update.Value.Payload.LastActivityWhen);
        Assert.Equal(UtcNow.AddDays(30), update.Value.Payload.AbsoluteExpiresWhen);
        Assert.Equal(UtcNow.AddHours(1), update.Value.ExpiresWhen);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenTheAbsoluteEndIsNearerThanTheIdleWindow_SlidesTheExpiryToTheAbsoluteEnd()
    {
        var mockContext = CreateContext();
        var session = CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-5));
        var stored = session with
        {
            ExpiresWhen = UtcNow.AddMinutes(10),
            Payload = session.Payload with { AbsoluteExpiresWhen = UtcNow.AddMinutes(10) },
        };
        var grantId = SetupGetSession(mockContext, stored);

        PersistedGrantUpdate<SessionGrant>? update = null;
        SetupTouch(mockContext, grantId, stored, touch => update = touch);

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.NotNull(update);
        Assert.Equal(UtcNow.AddMinutes(10), update.Value.ExpiresWhen);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenAConcurrentRequestAddedAClient_TouchesTheSessionAsStored()
    {
        var mockContext = CreateContext();
        var session = CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-5));
        var stored = session with
        {
            Payload = session.Payload with { ClientIds = ["client-a", "client-b"] },
        };
        var grantId = SetupGetSession(mockContext, session);

        PersistedGrantUpdate<SessionGrant>? update = null;
        SetupTouch(mockContext, grantId, stored, touch => update = touch);

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.NotNull(update);
        Assert.Equal(new[] { "client-a", "client-b" }, update.Value.Payload.ClientIds);
        Assert.Equal(UtcNow, update.Value.Payload.LastActivityWhen);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenAnotherRequestTouchedTheSessionFirst_MakesNoChange()
    {
        var mockContext = CreateContext();
        var session = CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-5));
        var stored = session with { Payload = session.Payload with { LastActivityWhen = UtcNow } };
        var grantId = SetupGetSession(mockContext, session);

        var applied = false;
        PersistedGrantUpdate<SessionGrant>? update = null;
        SetupTouch(
            mockContext,
            grantId,
            stored,
            touch =>
            {
                applied = true;
                update = touch;
            }
        );

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.True(applied);
        Assert.Null(update);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenEveryTouchLosesARace_ReturnsTrue()
    {
        var mockContext = CreateContext();
        var session = CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-5));
        var grantId = SetupGetSession(mockContext, session);
        MockPersistedGrantService
            .Setup(x =>
                x.UpdatePayloadAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    It.IsAny<
                        Func<PersistedGrant<SessionGrant>, PersistedGrantUpdate<SessionGrant>?>
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new StoreConcurrencyException("conflict"))
            .Verifiable();

        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.True(result);
    }

    [Fact]
    public async Task ValidateAndTouchAsync_WhenWithinGranularity_DoesNotWrite()
    {
        var mockContext = CreateContext();
        SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddSeconds(-10))
        );

        // No UpdatePayloadAsync setup exists; a strict mock would throw if the window were persisted.
        var result = await Service.ValidateAndTouchAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.True(result);
    }

    [Fact]
    public async Task RevokeAsync_WhenThisCallClaimsTheSession_DispatchesItsTerminationAndReturnsTrue()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var grantId = SetupGrantId();
        SetupClaim(mockContext, grantId, claimed: true);
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.AdministrativeRevocation
                        && c.Termination.SessionId == SessionId
                        && c.Termination.SubjectId == SubjectId
                        && c.Termination.ParticipatingClientIds.Contains("client-a")
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAsync(
            mockContext.Object,
            SessionId,
            SessionTerminationReasons.AdministrativeRevocation,
            CancellationToken.None
        );

        Assert.True(result);
    }

    [Fact]
    public async Task RevokeAsync_WhenAnotherCallerTerminatedTheSessionFirst_ReturnsFalseWithoutDispatching()
    {
        var mockContext = CreateContext();
        var grantId = SetupGrantId();
        SetupClaim(mockContext, grantId, claimed: false);

        var result = await Service.RevokeAsync(
            mockContext.Object,
            SessionId,
            SessionTerminationReasons.AdministrativeRevocation,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task RevokeAsync_WhenTheSessionIsMissing_ReturnsFalse()
    {
        var mockContext = CreateContext();
        var grantId = SetupGrantId();
        SetupClaim(mockContext, grantId, claimed: false);

        var result = await Service.RevokeAsync(
            mockContext.Object,
            SessionId,
            SessionTerminationReasons.AdministrativeRevocation,
            CancellationToken.None
        );

        Assert.False(result);
    }

    #endregion

    #region TerminateIfEndedAsync Tests

    [Fact]
    public async Task TerminateIfEndedAsync_WhenTheSessionWasIdleTooLong_TerminatesItAndReturnsTrue()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var grantId = SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromMinutes(30), UtcNow.AddHours(-1))
        );
        SetupClaim(mockContext, grantId, claimed: true);
        SetupTermination(mockMediator, SessionTerminationReasons.IdleTimeout);

        var result = await Service.TerminateIfEndedAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.True(result);
    }

    [Fact]
    public async Task TerminateIfEndedAsync_WhenAClientJoinedTheSessionBeforeTheClaim_NotifiesIt()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var session = CreateIdleSession(TimeSpan.FromMinutes(30), UtcNow.AddHours(-1));
        var grantId = SetupGetSession(mockContext, session);
        SetupClaim(
            mockContext,
            grantId,
            session with
            {
                Status = PersistedGrantStatus.Revoked,
                Payload = session.Payload with { ClientIds = ["client-a", "client-b"] },
            }
        );
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.IdleTimeout
                        && c.Termination.SessionId == SessionId
                        && c.Termination.ParticipatingClientIds.Contains("client-b")
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.TerminateIfEndedAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.True(result);
    }

    [Fact]
    public async Task TerminateIfEndedAsync_WhenTheSessionHasNotEnded_ReturnsFalse()
    {
        var mockContext = CreateContext();
        SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddMinutes(-5))
        );

        // No RevokeSessionOnceAsync setup exists; a strict mock would throw if the session were claimed.
        var result = await Service.TerminateIfEndedAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task TerminateIfEndedAsync_WhenTheSessionGrantHasNoExpiration_Throws()
    {
        var mockContext = CreateContext();
        SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromHours(1), UtcNow.AddHours(-2)) with
            {
                ExpiresWhen = null,
            }
        );

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.TerminateIfEndedAsync(
                mockContext.Object,
                SessionId,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task TerminateIfEndedAsync_WhenTheSessionIsRevoked_ReturnsFalse()
    {
        var mockContext = CreateContext();
        SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromMinutes(30), UtcNow.AddHours(-1)) with
            {
                Status = PersistedGrantStatus.Revoked,
            }
        );

        var result = await Service.TerminateIfEndedAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task TerminateIfEndedAsync_WhenAnotherCallerTerminatedItFirst_ReturnsFalse()
    {
        var mockContext = CreateContext();
        var grantId = SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromMinutes(30), UtcNow.AddHours(-1))
        );
        SetupClaim(mockContext, grantId, claimed: false);

        var result = await Service.TerminateIfEndedAsync(
            mockContext.Object,
            SessionId,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task TerminateIfEndedAsync_WhenTheDispatchFailsAfterTheClaim_Throws()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var grantId = SetupGetSession(
            mockContext,
            CreateIdleSession(TimeSpan.FromMinutes(30), UtcNow.AddHours(-1))
        );
        SetupClaim(mockContext, grantId, claimed: true);
        mockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<OnSessionTerminatedCommand>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new InvalidOperationException("boom"))
            .Verifiable();

        // The claim has already revoked the grants of the session, so the failure leaves no token of it active.
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.TerminateIfEndedAsync(
                mockContext.Object,
                SessionId,
                CancellationToken.None
            )
        );
    }

    #endregion

    #region GetSessionsAsync / RevokeAllAsync Tests

    private static JsonSerializerOptions JsonOptions { get; } = new();

    private Mock<IGrantStore> SetupSessionEnumeration(
        Mock<OpenIdContext> mockContext,
        params PersistedGrant[] envelopes
    )
    {
        var mockEnvironment = CreateStrictMock<OpenIdEnvironment>();
        mockEnvironment.SetupGet(x => x.JsonSerializerOptions).Returns(JsonOptions).Verifiable();
        mockContext.SetupGet(x => x.Environment).Returns(mockEnvironment.Object).Verifiable();

        return SetupSessionIdEnumeration(envelopes);
    }

    private Mock<IGrantStore> SetupSessionIdEnumeration(params PersistedGrant[] envelopes)
    {
        var mockStoreManager = CreateStrictMock<IStoreManager>();
        var mockGrantStore = CreateStrictMock<IGrantStore>();
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockStoreManager.Object)
            .Verifiable();
        mockStoreManager
            .Setup(x => x.GetStore<IGrantStore>())
            .Returns(mockGrantStore.Object)
            .Verifiable();
        mockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        mockGrantStore
            .Setup(x =>
                x.GetPageAsync(
                    It.IsAny<GrantFilter>(),
                    It.IsAny<PageRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new PagedResult<PersistedGrant> { Items = envelopes, NextCursor = null })
            .Verifiable();
        return mockGrantStore;
    }

    private void SetupSessionGrantIds() =>
        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(
                    TenantId,
                    OpenIdConstants.PersistedGrantTypes.Session,
                    It.IsAny<string>()
                )
            )
            .Returns(
                (string tenantId, string grantType, string grantKey) =>
                    new PersistedGrantId
                    {
                        TenantId = tenantId,
                        GrantType = grantType,
                        HashedKey = grantKey,
                    }
            )
            .Verifiable();

    private void SetupSessionClaim(
        Mock<OpenIdContext> mockContext,
        string sessionId,
        params string[] clientIds
    ) =>
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeSessionOnceAsync<SessionGrant>(
                    mockContext.Object,
                    It.Is<PersistedGrantId>(id => id.HashedKey == sessionId),
                    UtcNow,
                    It.IsAny<
                        Func<
                            PersistedGrant<SessionGrant>,
                            CancellationToken,
                            ValueTask<IReadOnlyList<IDispatchJob>>
                        >
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                new ValueTask<PersistedGrant<SessionGrant>?>(
                    CreateClaimedSession(sessionId, clientIds)
                )
            )
            .Verifiable();

    private void SetupLostSessionClaim(Mock<OpenIdContext> mockContext, string sessionId)
    {
        PersistedGrant<SessionGrant>? lost = null;

        MockPersistedGrantService
            .Setup(x =>
                x.RevokeSessionOnceAsync<SessionGrant>(
                    mockContext.Object,
                    It.Is<PersistedGrantId>(id => id.HashedKey == sessionId),
                    UtcNow,
                    It.IsAny<
                        Func<
                            PersistedGrant<SessionGrant>,
                            CancellationToken,
                            ValueTask<IReadOnlyList<IDispatchJob>>
                        >
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<PersistedGrant<SessionGrant>?>(lost))
            .Verifiable();
    }

    private void SetupSubjectSessionClaim(
        Mock<OpenIdContext> mockContext,
        string sessionId,
        params string[] clientIds
    ) =>
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeSessionOnceAsync<SessionGrant>(
                    mockContext.Object,
                    It.Is<PersistedGrantId>(id => id.HashedKey == sessionId),
                    UtcNow,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                new ValueTask<PersistedGrant<SessionGrant>?>(
                    CreateClaimedSession(sessionId, clientIds)
                )
            )
            .Verifiable();

    private void SetupLostSubjectSessionClaim(Mock<OpenIdContext> mockContext, string sessionId)
    {
        PersistedGrant<SessionGrant>? lost = null;

        MockPersistedGrantService
            .Setup(x =>
                x.RevokeSessionOnceAsync<SessionGrant>(
                    mockContext.Object,
                    It.Is<PersistedGrantId>(id => id.HashedKey == sessionId),
                    UtcNow,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<PersistedGrant<SessionGrant>?>(lost))
            .Verifiable();
    }

    private void SetupSubjectRevocation() =>
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.IsAny<OpenIdContext>(),
                    It.Is<GrantFilter>(f =>
                        f.SubjectId == SubjectId && f.SessionId == null && !f.WithoutSession
                    ),
                    UtcNow,
                    It.IsAny<IReadOnlyList<IDispatchJob>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(0L)
            .Verifiable();

    private void SetupSessionlessRevocation() =>
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.IsAny<OpenIdContext>(),
                    It.Is<GrantFilter>(f =>
                        f.SubjectId == SubjectId && f.SessionId == null && f.WithoutSession
                    ),
                    UtcNow,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(0L)
            .Verifiable();

    private static PersistedGrant CreateEnvelope(
        string sessionId,
        DateTimeOffset createdWhen,
        DateTimeOffset? revokedWhen = null,
        TimeSpan? idleTimeout = null,
        DateTimeOffset? lastActivityWhen = null,
        IReadOnlyList<string>? clientIds = null,
        DateTimeOffset? absoluteExpiresWhen = null
    ) =>
        new()
        {
            GrantType = OpenIdConstants.PersistedGrantTypes.Session,
            HashedKey = "hk-" + sessionId,
            GrantId = "gid-" + sessionId,
            ConcurrencyToken = "ct",
            TenantId = TenantId,
            ClientId = null,
            SubjectId = SubjectId,
            SessionId = sessionId,
            RefreshTokenLineageId = null,
            CreatedWhen = createdWhen,
            ExpiresWhen = absoluteExpiresWhen ?? createdWhen.AddDays(30),
            RevokedWhen = revokedWhen,
            ConsumedWhen = null,
            ProtectedPayload = TestGrantPayloadProtector.Protect(
                new SessionGrant
                {
                    AuthTime = createdWhen,
                    ClientIds = clientIds ?? [],
                    LastActivityWhen = lastActivityWhen ?? createdWhen,
                    IdleTimeout = idleTimeout ?? TimeSpan.FromDays(30),
                    AbsoluteExpiresWhen = absoluteExpiresWhen ?? createdWhen.AddDays(30),
                },
                JsonOptions
            ),
        };

    [Fact]
    public async Task GetSessionsAsync_ReturnsActiveNewestFirst_SkippingRevoked()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        SetupSessionEnumeration(
            mockContext,
            CreateEnvelope("older", UtcNow.AddMinutes(-20)),
            CreateEnvelope("revoked", UtcNow.AddMinutes(-10), revokedWhen: UtcNow),
            CreateEnvelope("newer", UtcNow.AddMinutes(-5))
        );

        var sessions = await Service.GetSessionsAsync(
            mockContext.Object,
            SubjectId,
            CancellationToken.None
        );

        Assert.Equal(["newer", "older"], sessions.Select(session => session.SessionId));
    }

    [Fact]
    public async Task GetSessionsAsync_SkipsIdleExpiredSessions()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        SetupSessionEnumeration(
            mockContext,
            CreateEnvelope(
                "idle",
                UtcNow.AddHours(-2),
                idleTimeout: TimeSpan.FromMinutes(30),
                lastActivityWhen: UtcNow.AddHours(-1)
            ),
            CreateEnvelope("live", UtcNow.AddMinutes(-1))
        );

        var sessions = await Service.GetSessionsAsync(
            mockContext.Object,
            SubjectId,
            CancellationToken.None
        );

        Assert.Equal(["live"], sessions.Select(session => session.SessionId));
    }

    [Fact]
    public async Task GetSessionsAsync_SkipsSessionsWhosePayloadIsUnreadable()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var unreadable = CreateEnvelope("unreadable", UtcNow.AddMinutes(-5));
        unreadable.ProtectedPayload = "unreadable";
        SetupSessionEnumeration(
            mockContext,
            unreadable,
            CreateEnvelope("live", UtcNow.AddMinutes(-1))
        );

        var sessions = await Service.GetSessionsAsync(
            mockContext.Object,
            SubjectId,
            CancellationToken.None
        );

        Assert.Equal(["live"], sessions.Select(session => session.SessionId));
    }

    [Fact]
    public async Task GetSessionsAsync_WhenASessionPayloadIsMalformed_Throws()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var malformed = CreateEnvelope("malformed", UtcNow.AddMinutes(-5));
        malformed.ProtectedPayload = """test:{"$ver":1,"$payload":{}}""";
        SetupSessionEnumeration(
            mockContext,
            malformed,
            CreateEnvelope("live", UtcNow.AddMinutes(-1))
        );

        await Assert.ThrowsAsync<JsonException>(async () =>
            await Service.GetSessionsAsync(mockContext.Object, SubjectId, CancellationToken.None)
        );
    }

    [Fact]
    public async Task GetSessionsAsync_WhenASessionGrantHasNoExpiration_Throws()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var malformed = CreateEnvelope("malformed", UtcNow.AddMinutes(-5));
        malformed.ExpiresWhen = null;
        SetupSessionEnumeration(
            mockContext,
            malformed,
            CreateEnvelope("live", UtcNow.AddMinutes(-1))
        );

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.GetSessionsAsync(mockContext.Object, SubjectId, CancellationToken.None)
        );
    }

    [Fact]
    public async Task GetSessionsAsync_SkipsSessionsPastTheirAbsoluteEnd()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        SetupSessionEnumeration(
            mockContext,
            CreateEnvelope(
                "ended",
                UtcNow.AddHours(-2),
                absoluteExpiresWhen: UtcNow.AddMinutes(-1)
            ),
            CreateEnvelope("live", UtcNow.AddMinutes(-1))
        );

        var sessions = await Service.GetSessionsAsync(
            mockContext.Object,
            SubjectId,
            CancellationToken.None
        );

        Assert.Equal(["live"], sessions.Select(session => session.SessionId));
    }

    [Fact]
    public async Task GetSessionsAsync_ReportsWhenTheSessionEndsUnlessItIsUsedAgain()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        SetupSessionEnumeration(
            mockContext,
            CreateEnvelope(
                "idle-window",
                UtcNow.AddMinutes(-20),
                idleTimeout: TimeSpan.FromMinutes(30),
                lastActivityWhen: UtcNow.AddMinutes(-10)
            )
        );

        var sessions = await Service.GetSessionsAsync(
            mockContext.Object,
            SubjectId,
            CancellationToken.None
        );

        var session = Assert.Single(sessions);
        Assert.Equal(UtcNow.AddMinutes(20), session.ExpiresWhen);
    }

    [Fact]
    public async Task RevokeAllAsync_DispatchesGlobalSignOutWithUnionedParticipants()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope("s1", UtcNow.AddMinutes(-10), clientIds: ["c1", "c2"]),
            CreateEnvelope("s2", UtcNow.AddMinutes(-5), clientIds: ["c2", "c3"])
        );
        SetupSessionGrantIds();
        SetupSubjectSessionClaim(mockContext, "s1", "c1", "c2");
        SetupSubjectSessionClaim(mockContext, "s2", "c2", "c3");
        SetupSubjectRevocation();

        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.GlobalSignOut
                        && c.Termination.SessionId == null
                        && c.Termination.SubjectId == SubjectId
                        && c.Termination.ParticipatingClientIds.Contains("c1")
                        && c.Termination.ParticipatingClientIds.Contains("c2")
                        && c.Termination.ParticipatingClientIds.Contains("c3")
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.GlobalSignOut,
            CancellationToken.None
        );

        Assert.Equal(2, result);
    }

    [Fact]
    public async Task RevokeAllAsync_WhenAClientJoinedASessionAfterItWasListed_NotifiesTheClient()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(CreateEnvelope("s1", UtcNow.AddMinutes(-10), clientIds: ["c1"]));
        SetupSessionGrantIds();
        SetupSubjectSessionClaim(mockContext, "s1", "c1", "c9");
        SetupSubjectRevocation();

        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.GlobalSignOut
                        && c.Termination.SessionId == null
                        && c.Termination.SubjectId == SubjectId
                        && c.Termination.ParticipatingClientIds.Contains("c9")
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.GlobalSignOut,
            CancellationToken.None
        );

        Assert.Equal(1, result);
    }

    [Fact]
    public async Task RevokeAllAsync_WhenASessionHasEndedButIsNotTerminated_ClaimsIt()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope(
                "s1",
                UtcNow.AddDays(-40),
                clientIds: ["c1"],
                absoluteExpiresWhen: UtcNow.AddDays(-10)
            )
        );
        SetupSessionGrantIds();
        SetupSubjectSessionClaim(mockContext, "s1", "c1");
        SetupSubjectRevocation();

        // The session ended but no caller terminated it, so this call claims it and notifies its relying parties.
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.GlobalSignOut
                        && c.Termination.SessionId == null
                        && c.Termination.SubjectId == SubjectId
                        && c.Termination.ParticipatingClientIds.Contains("c1")
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.GlobalSignOut,
            CancellationToken.None
        );

        Assert.Equal(1, result);
    }

    [Fact]
    public async Task RevokeAllAsync_WhenAnotherCallerTerminatedASession_NotifiesOnlyTheRelyingPartiesOfTheSessionsItClaimed()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope("s1", UtcNow.AddMinutes(-10), clientIds: ["c1", "c2"]),
            CreateEnvelope("s2", UtcNow.AddMinutes(-5), clientIds: ["c2", "c3"])
        );
        SetupSessionGrantIds();
        SetupSubjectSessionClaim(mockContext, "s1", "c1", "c2");
        SetupLostSubjectSessionClaim(mockContext, "s2");
        SetupSubjectRevocation();

        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.GlobalSignOut
                        && c.Termination.SessionId == null
                        && c.Termination.SubjectId == SubjectId
                        && c.Termination.ParticipatingClientIds.Contains("c1")
                        && c.Termination.ParticipatingClientIds.Contains("c2")
                        && !c.Termination.ParticipatingClientIds.Contains("c3")
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.GlobalSignOut,
            CancellationToken.None
        );

        Assert.Equal(1, result);
    }

    [Fact]
    public async Task RevokeAllAsync_WhenTheDispatchFails_HasRevokedTheSubjectsGrants()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(CreateEnvelope("s1", UtcNow.AddMinutes(-10), clientIds: ["c1"]));
        SetupSessionGrantIds();
        SetupSubjectSessionClaim(mockContext, "s1", "c1");

        // The subject's grants are revoked before the dispatch, so the failure leaves none of them active.
        SetupSubjectRevocation();
        mockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<OnSessionTerminatedCommand>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new InvalidOperationException("dispatch"))
            .Verifiable();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.RevokeAllAsync(
                mockContext.Object,
                SubjectId,
                SessionTerminationReasons.GlobalSignOut,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RevokeAllAsync_WhenAnotherCallerTerminatedEverySession_StillRevokesTheSubjectsGrantsAndDispatches()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(CreateEnvelope("s1", UtcNow.AddMinutes(-10), clientIds: ["c1"]));
        SetupSessionGrantIds();
        SetupLostSubjectSessionClaim(mockContext, "s1");
        SetupSubjectRevocation();

        // The subject-wide termination is dispatched even though this call claimed no session, so the grants the
        // subject holds outside a listed session are still revoked and every subject-wide termination is observed.
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.GlobalSignOut
                        && c.Termination.SessionId == null
                        && c.Termination.SubjectId == SubjectId
                        && c.Termination.ParticipatingClientIds.Count == 0
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.GlobalSignOut,
            CancellationToken.None
        );

        Assert.Equal(0, result);
    }

    [Fact]
    public async Task RevokeAllAsync_WhenTheSubjectHasNoSession_StillRevokesTheSubjectsGrantsAndDispatches()
    {
        // No session is listed, so the tenant of the context is never read.
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration();
        SetupSubjectRevocation();

        // A password-grant or device-flow token has no listed session; the subject-wide termination still revokes it.
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.GlobalSignOut
                        && c.Termination.SessionId == null
                        && c.Termination.SubjectId == SubjectId
                        && c.Termination.ParticipatingClientIds.Count == 0
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.GlobalSignOut,
            CancellationToken.None
        );

        Assert.Equal(0, result);
    }

    [Fact]
    public async Task RevokeAllAsync_WhenTheSubjectIsEmpty_Throws()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Service.RevokeAllAsync(
                mockContext.Object,
                subjectId: string.Empty,
                SessionTerminationReasons.GlobalSignOut,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RevokeAllExceptAsync_TerminatesEachOtherSessionIndividually_RetainingCurrent()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope("s1", UtcNow.AddMinutes(-10)),
            CreateEnvelope("s2", UtcNow.AddMinutes(-5)),
            CreateEnvelope("s3", UtcNow.AddMinutes(-1))
        );
        SetupSessionGrantIds();
        SetupSessionClaim(mockContext, "s1");
        SetupSessionClaim(mockContext, "s3");
        SetupSessionlessRevocation();

        // Each retained-exclusive session is terminated on its own (SessionId set, not a subject-wide null), with the
        // self-service reason.
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.UserInitiated
                        && c.Termination.SessionId != null
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllExceptAsync(
            mockContext.Object,
            SubjectId,
            exceptSessionId: "s2",
            SessionTerminationReasons.UserInitiated,
            CancellationToken.None
        );

        Assert.Equal(2, result);

        mockMediator.Verify(
            x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c => c.Termination.SessionId == "s1"),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        mockMediator.Verify(
            x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c => c.Termination.SessionId == "s3"),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        mockMediator.Verify(
            x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c => c.Termination.SessionId == "s2"),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task RevokeAllExceptAsync_WhenAnotherCallerTerminatedASession_DispatchesOnlyTheSessionsItClaimed()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope("s1", UtcNow.AddMinutes(-10)),
            CreateEnvelope("s2", UtcNow.AddMinutes(-5)),
            CreateEnvelope("s3", UtcNow.AddMinutes(-1))
        );
        SetupSessionGrantIds();
        SetupSessionClaim(mockContext, "s1");
        SetupLostSessionClaim(mockContext, "s3");
        SetupSessionlessRevocation();

        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.UserInitiated
                        && c.Termination.SessionId == "s1"
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllExceptAsync(
            mockContext.Object,
            SubjectId,
            exceptSessionId: "s2",
            SessionTerminationReasons.UserInitiated,
            CancellationToken.None
        );

        Assert.Equal(1, result);
    }

    [Fact]
    public async Task RevokeAllExceptAsync_WhenTheDispatchFails_HasRevokedTheGrantsIssuedUnderNoSession()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope("s1", UtcNow.AddMinutes(-10), clientIds: ["c1"]),
            CreateEnvelope("s2", UtcNow.AddMinutes(-5))
        );
        SetupSessionGrantIds();
        SetupSessionClaim(mockContext, "s1", "c1");

        // The grants issued under no session are revoked before the dispatch, so the failure leaves only the retained
        // session's grants active.
        SetupSessionlessRevocation();
        mockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<OnSessionTerminatedCommand>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new InvalidOperationException("dispatch"))
            .Verifiable();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.RevokeAllExceptAsync(
                mockContext.Object,
                SubjectId,
                exceptSessionId: "s2",
                SessionTerminationReasons.PasswordChanged,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RevokeAllExceptAsync_WhenASessionHasEndedButIsNotTerminated_ClaimsIt()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope(
                "s1",
                UtcNow.AddDays(-40),
                clientIds: ["c1"],
                absoluteExpiresWhen: UtcNow.AddDays(-10)
            ),
            CreateEnvelope("s2", UtcNow.AddMinutes(-5))
        );
        SetupSessionGrantIds();
        SetupSessionClaim(mockContext, "s1", "c1");
        SetupSessionlessRevocation();

        // The session ended but no caller terminated it, so this call claims it and notifies its relying parties.
        mockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<OnSessionTerminatedCommand>(c =>
                        c.Termination.Reason == SessionTerminationReasons.PasswordChanged
                        && c.Termination.SessionId == "s1"
                        && c.Termination.SubjectId == SubjectId
                        && c.Termination.ParticipatingClientIds.Contains("c1")
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllExceptAsync(
            mockContext.Object,
            SubjectId,
            exceptSessionId: "s2",
            SessionTerminationReasons.PasswordChanged,
            CancellationToken.None
        );

        Assert.Equal(1, result);
    }

    [Fact]
    public async Task RevokeAllExceptAsync_WhenTheSubjectIsEmpty_Throws()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Service.RevokeAllExceptAsync(
                mockContext.Object,
                subjectId: string.Empty,
                exceptSessionId: "s2",
                SessionTerminationReasons.UserInitiated,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RevokeAllExceptAsync_WhenTheRetainedSessionIsEmpty_Throws()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Service.RevokeAllExceptAsync(
                mockContext.Object,
                SubjectId,
                exceptSessionId: string.Empty,
                SessionTerminationReasons.UserInitiated,
                CancellationToken.None
            )
        );
    }

    #endregion

    #region Back-channel logout Tests

    private sealed record TestJob(string ClientId) : IDispatchJob;

    private void SetupNotifiedClients(
        Mock<OpenIdContext> mockContext,
        string? sessionId,
        params string[] clientIds
    )
    {
        foreach (var clientId in clientIds)
        {
            var client = CreateStrictMock<OpenIdClient>().Object;
            var job = new TestJob(clientId);

            MockClientResolver
                .Setup(x =>
                    x.ResolveClientOrDefaultAsync(
                        mockContext.Object,
                        clientId,
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(client)
                .Verifiable();

            MockBackChannelLogoutNotifier
                .Setup(x =>
                    x.CreateJobAsync(
                        mockContext.Object,
                        client,
                        SubjectId,
                        sessionId,
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(job)
                .Verifiable();
        }
    }

    [Fact]
    public async Task RevokeAsync_WhenThisCallClaimsTheSession_HasTheClaimDispatchALogoutJobForEachNotifiedClient()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var grantId = SetupGrantId();
        SetupNotifiedClients(mockContext, SessionId, "c1", "c3");

        var claimed = CreateClaimedSession(SessionId, "c1", "c2", "c3");
        IReadOnlyList<IDispatchJob>? jobs = null;
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeSessionOnceAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    UtcNow,
                    It.IsAny<
                        Func<
                            PersistedGrant<SessionGrant>,
                            CancellationToken,
                            ValueTask<IReadOnlyList<IDispatchJob>>
                        >
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                async (
                    OpenIdContext _,
                    PersistedGrantId _,
                    DateTimeOffset _,
                    Func<
                        PersistedGrant<SessionGrant>,
                        CancellationToken,
                        ValueTask<IReadOnlyList<IDispatchJob>>
                    > createJobsAsync,
                    CancellationToken token
                ) =>
                {
                    jobs = await createJobsAsync(claimed, token);
                    return (PersistedGrant<SessionGrant>?)claimed;
                }
            )
            .Verifiable();

        mockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<OnSessionTerminatedCommand>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAsync(
            mockContext.Object,
            SessionId,
            SessionTerminationReasons.AdministrativeRevocation,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.Equal<IDispatchJob>([new TestJob("c1"), new TestJob("c3")], jobs ?? []);
    }

    private void SetupFailingClient(
        Mock<OpenIdContext> mockContext,
        string? sessionId,
        string clientId
    )
    {
        var client = CreateStrictMock<OpenIdClient>().Object;

        MockClientResolver
            .Setup(x =>
                x.ResolveClientOrDefaultAsync(
                    mockContext.Object,
                    clientId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(client)
            .Verifiable();

        MockBackChannelLogoutNotifier
            .Setup(x =>
                x.CreateJobAsync(
                    mockContext.Object,
                    client,
                    SubjectId,
                    sessionId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InvalidOperationException("The signing key is unavailable."))
            .Verifiable();
    }

    [Fact]
    public async Task RevokeAsync_WhenAClientsLogoutJobCannotBeBuilt_StillClaimsTheSessionWithTheOtherJobs()
    {
        var mockContext = CreateContextWithMediator(out var mockMediator);
        var grantId = SetupGrantId();
        SetupFailingClient(mockContext, SessionId, "c1");
        SetupNotifiedClients(mockContext, SessionId, "c3");

        var claimed = CreateClaimedSession(SessionId, "c1", "c3");
        IReadOnlyList<IDispatchJob>? jobs = null;
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeSessionOnceAsync<SessionGrant>(
                    mockContext.Object,
                    grantId,
                    UtcNow,
                    It.IsAny<
                        Func<
                            PersistedGrant<SessionGrant>,
                            CancellationToken,
                            ValueTask<IReadOnlyList<IDispatchJob>>
                        >
                    >(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                async (
                    OpenIdContext _,
                    PersistedGrantId _,
                    DateTimeOffset _,
                    Func<
                        PersistedGrant<SessionGrant>,
                        CancellationToken,
                        ValueTask<IReadOnlyList<IDispatchJob>>
                    > createJobsAsync,
                    CancellationToken token
                ) =>
                {
                    jobs = await createJobsAsync(claimed, token);
                    return (PersistedGrant<SessionGrant>?)claimed;
                }
            )
            .Verifiable();

        mockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<OnSessionTerminatedCommand>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAsync(
            mockContext.Object,
            SessionId,
            SessionTerminationReasons.AdministrativeRevocation,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.Equal<IDispatchJob>([new TestJob("c3")], jobs ?? []);
    }

    [Fact]
    public async Task RevokeAllAsync_WhenAClientsLogoutJobCannotBeBuilt_StillRevokesTheSubjectsGrantsWithTheOtherJobs()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope("s1", UtcNow.AddMinutes(-10), clientIds: ["c1", "c2"])
        );
        SetupSessionGrantIds();
        SetupSubjectSessionClaim(mockContext, "s1", "c1", "c2");
        SetupFailingClient(mockContext, sessionId: null, "c1");
        SetupNotifiedClients(mockContext, sessionId: null, "c2");

        IReadOnlyList<IDispatchJob>? dispatched = null;
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.IsAny<OpenIdContext>(),
                    It.Is<GrantFilter>(f => f.SubjectId == SubjectId && !f.WithoutSession),
                    UtcNow,
                    It.IsAny<IReadOnlyList<IDispatchJob>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    GrantFilter _,
                    DateTimeOffset _,
                    IReadOnlyList<IDispatchJob> jobs,
                    CancellationToken _
                ) => dispatched = jobs
            )
            .ReturnsAsync(0L)
            .Verifiable();

        mockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<OnSessionTerminatedCommand>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.GlobalSignOut,
            CancellationToken.None
        );

        Assert.Equal(1, result);
        Assert.Equal<IDispatchJob>([new TestJob("c2")], dispatched ?? []);
    }

    [Fact]
    public async Task RevokeAllAsync_WhenAdditionalClientsAreNamed_NotifiesThemWithTheSessionsClients()
    {
        // No session is listed, so the tenant of the context is never read.
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration();
        SetupNotifiedClients(mockContext, sessionId: null, "c9");

        IReadOnlyList<IDispatchJob>? dispatched = null;
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.IsAny<OpenIdContext>(),
                    It.Is<GrantFilter>(f => f.SubjectId == SubjectId && !f.WithoutSession),
                    UtcNow,
                    It.IsAny<IReadOnlyList<IDispatchJob>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    GrantFilter _,
                    DateTimeOffset _,
                    IReadOnlyList<IDispatchJob> jobs,
                    CancellationToken _
                ) => dispatched = jobs
            )
            .ReturnsAsync(0L)
            .Verifiable();

        mockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<OnSessionTerminatedCommand>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.Logout,
            ["c9"],
            CancellationToken.None
        );

        Assert.Equal(0, result);
        Assert.Equal<IDispatchJob>([new TestJob("c9")], dispatched ?? []);
    }

    [Fact]
    public async Task RevokeAllAsync_HasTheSubjectRevocationDispatchTheSubjectWideLogoutJobs()
    {
        var mockContext = CreateContext();
        var mockMediator = CreateStrictMock<IMediator>();
        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        SetupSessionIdEnumeration(
            CreateEnvelope("s1", UtcNow.AddMinutes(-10), clientIds: ["c1", "c2"])
        );
        SetupSessionGrantIds();
        SetupSubjectSessionClaim(mockContext, "s1", "c1", "c2");
        SetupNotifiedClients(mockContext, sessionId: null, "c1", "c2");

        IReadOnlyList<IDispatchJob>? dispatched = null;
        MockPersistedGrantService
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.IsAny<OpenIdContext>(),
                    It.Is<GrantFilter>(f =>
                        f.SubjectId == SubjectId && f.SessionId == null && !f.WithoutSession
                    ),
                    UtcNow,
                    It.IsAny<IReadOnlyList<IDispatchJob>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    GrantFilter _,
                    DateTimeOffset _,
                    IReadOnlyList<IDispatchJob> jobs,
                    CancellationToken _
                ) => dispatched = jobs
            )
            .ReturnsAsync(0L)
            .Verifiable();

        mockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<OnSessionTerminatedCommand>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Service.RevokeAllAsync(
            mockContext.Object,
            SubjectId,
            SessionTerminationReasons.GlobalSignOut,
            CancellationToken.None
        );

        Assert.Equal(1, result);
        Assert.Equal<IDispatchJob>([new TestJob("c1"), new TestJob("c2")], dispatched ?? []);
    }

    #endregion
}
