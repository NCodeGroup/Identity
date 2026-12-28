// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Moq.Protected;
using NCode.Identity.AspNetCore;
using NCode.Identity.Cryptography;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Management.Auditing;
using NCode.Identity.OpenId.Management.Contracts.Principals;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Management.Endpoints.Principals;

public sealed class PrincipalApiEndpointHandlerTests : IDisposable
{
    private const string TenantId = "tenant-1";
    private const string PrincipalId = "principal-1";
    private const string ConcurrencyToken = "token-1";

    private MockRepository MockRepository { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IFederatedPrincipalStore> MockFederatedPrincipalStore { get; }
    private Mock<IAuthorizationService> MockAuthorizationService { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IPostCommitSecurityEffects> MockPostCommitSecurityEffects { get; }
    private Mock<IOpenIdContextFactory> MockOpenIdContextFactory { get; }
    private Mock<IManagementAuditRecorder> MockManagementAuditRecorder { get; }
    private List<string> Calls { get; } = [];
    private PrincipalApiEndpointHandler Handler { get; }

    public PrincipalApiEndpointHandlerTests()
    {
        MockRepository = new MockRepository(MockBehavior.Strict);
        MockStoreManagerFactory = MockRepository.Create<IStoreManagerFactory>();
        MockStoreManager = MockRepository.Create<IStoreManager>();
        MockFederatedPrincipalStore = MockRepository.Create<IFederatedPrincipalStore>();
        MockAuthorizationService = MockRepository.Create<IAuthorizationService>();
        MockCryptoService = MockRepository.Create<ICryptoService>();
        MockPostCommitSecurityEffects = MockRepository.Create<IPostCommitSecurityEffects>();
        MockOpenIdContextFactory = MockRepository.Create<IOpenIdContextFactory>();
        MockManagementAuditRecorder = MockRepository.Create<IManagementAuditRecorder>();

        Handler = new PrincipalApiEndpointHandler(
            MockStoreManagerFactory.Object,
            MockAuthorizationService.Object,
            MockCryptoService.Object,
            MockPostCommitSecurityEffects.Object,
            MockOpenIdContextFactory.Object,
            MockManagementAuditRecorder.Object
        );
    }

    public void Dispose()
    {
        MockRepository.Verify();
    }

    #region Helpers

    private void SetupAuthorization(AuthorizationResult result)
    {
        MockAuthorizationService
            .Setup(x =>
                x.AuthorizeAsync(
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<object?>(),
                    It.IsAny<IEnumerable<IAuthorizationRequirement>>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();
    }

    // Mocks the store manager and reads the principal; the store manager is only created once authorization succeeded.
    private void SetupPrincipal(PersistedFederatedPrincipal? principal)
    {
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IFederatedPrincipalStore>())
            .Returns(MockFederatedPrincipalStore.Object)
            .Verifiable();
        MockFederatedPrincipalStore
            .Setup(x => x.GetOrDefaultAsync(PrincipalId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(principal)
            .Verifiable();
    }

    // Only the paths that change the block state write it.
    private void SetupBlockStateWritten(bool isBlocked)
    {
        MockFederatedPrincipalStore
            .Setup(x =>
                x.UpdateAsync(
                    It.Is<PersistedFederatedPrincipal>(p => p.IsBlocked == isBlocked),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
    }

    // Mocks the addressed-tenant context the block path materializes; a loose context suffices as it is only passed
    // through to the (strict) security effects and disposed.
    private void SetupTenantContext()
    {
        var openIdContext = MockRepository.Create<OpenIdContext>();
        openIdContext
            .Protected()
            .Setup<ValueTask>("DisposeAsyncCore")
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockOpenIdContextFactory
            .Setup(x =>
                x.CreateForTenantAsync(
                    It.IsAny<HttpContext>(),
                    TenantId,
                    It.IsAny<IMediator>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(openIdContext.Object)
            .Verifiable();
    }

    private void SetupSessionsTerminated()
    {
        MockPostCommitSecurityEffects
            .Setup(x =>
                x.TerminateSessionsAsync(
                    It.IsAny<OpenIdContext>(),
                    PrincipalId,
                    SessionTerminationReasons.UserBlocked
                )
            )
            .Callback(() => Calls.Add("sessions"))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
    }

    private void SetupAudit()
    {
        MockManagementAuditRecorder
            .Setup(x =>
                x.RecordResourceChangeAsync(
                    It.IsAny<HttpContext>(),
                    It.Is<ResourceChangeAuditEvent>(e =>
                        e.ResourceType == ManagementResourceTypes.Principal
                        && e.ResourceId == PrincipalId
                    )
                )
            )
            .Callback(() => Calls.Add("audit"))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
    }

    private static PersistedFederatedPrincipal CreatePrincipal(bool isBlocked) =>
        new()
        {
            TenantId = TenantId,
            PrincipalId = PrincipalId,
            IsBlocked = isBlocked,
            ConcurrencyToken = ConcurrencyToken,
        };

    private static HttpContext CreateHttpContext(bool authenticated)
    {
        var identity = authenticated
            ? new ClaimsIdentity(authenticationType: "test")
            : new ClaimsIdentity();
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(Mock.Of<IMediator>());
        return new DefaultHttpContext
        {
            User = new ClaimsPrincipal(identity),
            RequestServices = serviceCollection.BuildServiceProvider(),
        };
    }

    #endregion

    #region GetPrincipalAsync Tests

    [Fact]
    public async Task GetPrincipalAsync_WhenNotAuthorized_ReturnsForbid()
    {
        SetupAuthorization(AuthorizationResult.Failed());
        var httpContext = CreateHttpContext(authenticated: true);

        var result = await Handler.GetPrincipalAsync(
            httpContext,
            TenantId,
            PrincipalId,
            CancellationToken.None
        );

        var problem = Assert.IsType<ProblemHttpResult>(result);

        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
    }

    [Fact]
    public async Task GetPrincipalAsync_WhenMissing_ReturnsNotFound()
    {
        SetupAuthorization(AuthorizationResult.Success());
        SetupPrincipal(principal: null);
        var httpContext = CreateHttpContext(authenticated: true);

        var result = await Handler.GetPrincipalAsync(
            httpContext,
            TenantId,
            PrincipalId,
            CancellationToken.None
        );

        var notFound = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, notFound.StatusCode);
    }

    [Fact]
    public async Task GetPrincipalAsync_WhenFound_ReturnsItsBlockState()
    {
        SetupAuthorization(AuthorizationResult.Success());
        SetupPrincipal(CreatePrincipal(isBlocked: true));
        var httpContext = CreateHttpContext(authenticated: true);

        var result = await Handler.GetPrincipalAsync(
            httpContext,
            TenantId,
            PrincipalId,
            CancellationToken.None
        );

        var json = Assert.IsType<JsonHttpResult<PrincipalResource>>(result);
        Assert.NotNull(json.Value);
        Assert.Equal(PrincipalId, json.Value.PrincipalId);
        Assert.True(json.Value.IsBlocked);
        Assert.Equal($"\"{ConcurrencyToken}\"", httpContext.Response.Headers.ETag.ToString());
    }

    #endregion

    #region BlockPrincipalAsync Tests

    [Fact]
    public async Task BlockPrincipalAsync_WhenMissing_ReturnsNotFoundWithoutEndingSessions()
    {
        SetupAuthorization(AuthorizationResult.Success());
        SetupPrincipal(principal: null);
        var httpContext = CreateHttpContext(authenticated: true);

        // No tenant context, session or audit scaffold: a strict-mock failure would mean a missing principal was acted
        // on.
        var result = await Handler.BlockPrincipalAsync(
            httpContext,
            TenantId,
            PrincipalId,
            CancellationToken.None
        );

        var notFound = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, notFound.StatusCode);
    }

    [Fact]
    public async Task BlockPrincipalAsync_WhenFound_BlocksThenEndsItsSessionsBeforeTheAudit()
    {
        SetupAuthorization(AuthorizationResult.Success());
        SetupPrincipal(CreatePrincipal(isBlocked: false));
        SetupBlockStateWritten(isBlocked: true);
        SetupTenantContext();
        SetupSessionsTerminated();
        SetupAudit();
        var httpContext = CreateHttpContext(authenticated: true);
        using var cancellationTokenSource = new CancellationTokenSource();

        var result = await Handler.BlockPrincipalAsync(
            httpContext,
            TenantId,
            PrincipalId,
            cancellationTokenSource.Token
        );

        Assert.IsType<NoContent>(result);
        Assert.Equal(["sessions", "audit"], Calls);
    }

    [Fact]
    public async Task BlockPrincipalAsync_WhenTheTenantIsNotServed_RefusesBeforeWriting()
    {
        SetupAuthorization(AuthorizationResult.Success());
        SetupPrincipal(CreatePrincipal(isBlocked: false));
        MockOpenIdContextFactory
            .Setup(x =>
                x.CreateForTenantAsync(
                    It.IsAny<HttpContext>(),
                    TenantId,
                    It.IsAny<IMediator>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(TypedResults.NotFound().AsException("The tenant is not served."))
            .Verifiable();
        var httpContext = CreateHttpContext(authenticated: true);

        // No UpdateAsync/SaveChangesAsync, session or audit scaffold: a strict-mock failure would mean the block was
        // written, its sessions ended or the change audited although the tenant is not served.
        await Assert.ThrowsAsync<HttpResultException>(async () =>
            await Handler.BlockPrincipalAsync(
                httpContext,
                TenantId,
                PrincipalId,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task BlockPrincipalAsync_WhenAlreadyBlocked_EndsItsSessionsWithoutWriting()
    {
        SetupAuthorization(AuthorizationResult.Success());
        SetupPrincipal(CreatePrincipal(isBlocked: true));
        SetupTenantContext();
        SetupSessionsTerminated();
        SetupAudit();
        var httpContext = CreateHttpContext(authenticated: true);
        using var cancellationTokenSource = new CancellationTokenSource();

        // No UpdateAsync/SaveChangesAsync scaffold: a strict-mock failure would mean an unchanged block state was
        // written.
        var result = await Handler.BlockPrincipalAsync(
            httpContext,
            TenantId,
            PrincipalId,
            cancellationTokenSource.Token
        );

        Assert.IsType<NoContent>(result);
        Assert.Equal(["sessions", "audit"], Calls);
    }

    #endregion

    #region UnblockPrincipalAsync Tests

    [Fact]
    public async Task UnblockPrincipalAsync_WhenBlocked_UnblocksWithoutEndingSessions()
    {
        SetupAuthorization(AuthorizationResult.Success());
        SetupPrincipal(CreatePrincipal(isBlocked: true));
        SetupBlockStateWritten(isBlocked: false);
        SetupAudit();
        var httpContext = CreateHttpContext(authenticated: true);

        // No tenant context or session scaffold: a strict-mock failure would mean an unblock ended sessions.
        var result = await Handler.UnblockPrincipalAsync(
            httpContext,
            TenantId,
            PrincipalId,
            CancellationToken.None
        );

        Assert.IsType<NoContent>(result);
    }

    #endregion

    #region Map Tests

    [Theory]
    [InlineData("GET", "/principals/{principalId}", new[] { 401, 403, 404 })]
    [InlineData("POST", "/principals/{principalId}/block", new[] { 401, 403, 404, 412 })]
    [InlineData("POST", "/principals/{principalId}/unblock", new[] { 401, 403, 404, 412 })]
    public async Task Map_Always_DeclaresAndDescribesEveryProblemARouteAnswers(
        string httpMethod,
        string routePattern,
        int[] statusCodes
    )
    {
        Assert.Equal(
            statusCodes,
            await EndpointProblemMetadata.ReadStatusCodesAsync(
                Handler,
                httpMethod,
                routePattern,
                CancellationToken.None
            )
        );
        Assert.Empty(
            await EndpointProblemMetadata.ReadUndescribedStatusCodesAsync(
                Handler,
                httpMethod,
                routePattern,
                CancellationToken.None
            )
        );
    }

    #endregion
}
