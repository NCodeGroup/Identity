// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using NCode.Identity.Cryptography;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.GlobalDirectory;
using NCode.Identity.OpenId.Management.Authorization;
using NCode.Identity.OpenId.Management.Contracts;
using NCode.Identity.OpenId.Management.Contracts.Dispatch;
using NCode.Identity.OpenId.Persistence;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Management.Endpoints.Dispatch;

public sealed class DispatchJobApiEndpointHandlerTests : IDisposable
{
    private const string CellName = "cell-a";
    private const string IdentifierCollection = "DispatchJobId";

    private MockRepository MockRepository { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IDispatchJobStore> MockJobStore { get; }
    private Mock<IAuthorizationService> MockAuthorizationService { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private DispatchJobApiEndpointHandler Handler { get; }

    public DispatchJobApiEndpointHandlerTests()
    {
        MockRepository = new MockRepository(MockBehavior.Strict);
        MockStoreManagerFactory = MockRepository.Create<IStoreManagerFactory>();
        MockStoreManager = MockRepository.Create<IStoreManager>();
        MockJobStore = MockRepository.Create<IDispatchJobStore>();
        MockAuthorizationService = MockRepository.Create<IAuthorizationService>();
        MockCryptoService = MockRepository.Create<ICryptoService>();
        Handler = new DispatchJobApiEndpointHandler(
            MockStoreManagerFactory.Object,
            MockAuthorizationService.Object,
            MockCryptoService.Object,
            TestPageCursorProtector.Instance,
            Options.Create(new CellOptions { Name = CellName })
        );
    }

    public void Dispose()
    {
        MockRepository.Verify();
    }

    #region Helpers

    private static DefaultHttpContext CreateHttpContext(bool authenticated)
    {
        var principal = authenticated
            ? new ClaimsPrincipal(new ClaimsIdentity(authenticationType: "test"))
            : new ClaimsPrincipal(new ClaimsIdentity());
        var httpContext = new DefaultHttpContext { User = principal };
        httpContext.Features.Set<IOpenIdContextFeature>(
            Mock.Of<IOpenIdContextFeature>(feature =>
                feature.OpenIdContext
                == Mock.Of<OpenIdContext>(context =>
                    context.Tenant == Mock.Of<OpenIdTenant>(tenant => tenant.TenantId == "mgmt")
                )
            )
        );
        return httpContext;
    }

    // Authorizes only a caller who holds the operation at the node of this cell, and records each node it is asked
    // about, so a test proves the route authorizes at the cell's node with the operation it names.
    private void SetupCellAuthority(
        bool holdsAuthority,
        List<(ResourceNode Node, IAuthorizationRequirement Requirement)> asked
    )
    {
        MockAuthorizationService
            .Setup(x =>
                x.AuthorizeAsync(
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<object?>(),
                    It.IsAny<IEnumerable<IAuthorizationRequirement>>()
                )
            )
            .Returns(
                (
                    ClaimsPrincipal _,
                    object? resource,
                    IEnumerable<IAuthorizationRequirement> requirements
                ) =>
                {
                    var node = Assert.IsType<ResourceNode>(resource);
                    asked.Add((node, Assert.Single(requirements)));
                    return Task.FromResult(
                        holdsAuthority
                            ? AuthorizationResult.Success()
                            : AuthorizationResult.Failed()
                    );
                }
            )
            .Verifiable();
    }

    private void SetupStore()
    {
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IDispatchJobStore>())
            .Returns(MockJobStore.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
    }

    private static string Identify(Guid jobId) =>
        TestPageCursorProtector.Instance.ProtectKey(IdentifierCollection, jobId);

    private static ParkedDispatchJob CreateParkedJob(Guid id, string? tenantId = "tenant-one") =>
        new()
        {
            Id = id,
            Kind = "audit.deliver",
            TenantId = tenantId,
            Attempts = 5,
            LastFailure = new DispatchJobFailure
            {
                ExceptionType = "System.InvalidOperationException",
                EventId = 1234,
            },
            CreatedWhen = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
            ParkedWhen = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
        };

    private static string[] MapRoutes(DispatchJobApiEndpointHandler handler)
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        handler.Map(app);

        return
        [
            .. ((IEndpointRouteBuilder)app)
                .DataSources.SelectMany(dataSource => dataSource.Endpoints)
                .OfType<RouteEndpoint>()
                .Select(endpoint =>
                {
                    var methods = endpoint
                        .Metadata.OfType<IHttpMethodMetadata>()
                        .SelectMany(metadata => metadata.HttpMethods);
                    return $"{string.Join(',', methods)} {endpoint.RoutePattern.RawText?.TrimEnd('/')}";
                })
                .Order(StringComparer.Ordinal),
        ];
    }

    #endregion

    #region Map Tests

    [Fact]
    public void Map_MapsTheListRetryAndDiscardRoutes()
    {
        var routes = MapRoutes(Handler);

        Assert.Equal(
            [
                "DELETE /dispatch/jobs/{jobId}",
                "GET /dispatch/jobs",
                "POST /dispatch/jobs/{jobId}/retry",
            ],
            routes
        );
    }

    #endregion

    #region ListParkedJobsAsync Tests

    [Fact]
    public async Task ListParkedJobsAsync_WhenTheCallerHoldsAuthorityAtTheCell_ListsTheParkedJobsWithoutAPayload()
    {
        var jobId = Guid.CreateVersion7();
        var asked = new List<(ResourceNode, IAuthorizationRequirement)>();
        SetupCellAuthority(holdsAuthority: true, asked);
        SetupStore();
        MockJobStore
            .Setup(x =>
                x.GetParkedPageAsync(
                    It.Is<PageRequest>(page => page.Cursor == "c1" && page.Limit == 7),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PagedResult<ParkedDispatchJob>
                {
                    Items = [CreateParkedJob(jobId)],
                    NextCursor = "next",
                }
            )
            .Verifiable();

        var result = await Handler.ListParkedJobsAsync(
            CreateHttpContext(authenticated: true),
            cursor: "c1",
            limit: 7,
            CancellationToken.None
        );

        var json = Assert.IsType<JsonHttpResult<CollectionResource<DispatchJobResource>>>(result);
        var collection = Assert.IsType<CollectionResource<DispatchJobResource>>(json.Value);
        Assert.Equal("next", collection.ContinuationToken);
        var resource = Assert.Single(collection.Items);
        Assert.Equal("audit.deliver", resource.Kind);
        Assert.Equal("tenant-one", resource.TenantId);
        Assert.Equal(5, resource.Attempts);
        Assert.Equal("System.InvalidOperationException", resource.LastFailureType);
        Assert.Equal(1234, resource.LastFailureEventId);
        Assert.NotEqual(jobId.ToString(), resource.Id);
        Assert.DoesNotContain(jobId.ToString("N"), resource.Id);
        Assert.Equal(
            jobId,
            TestPageCursorProtector.Instance.UnprotectKey(IdentifierCollection, resource.Id)
        );

        var (node, requirement) = Assert.Single(asked);
        Assert.Equal(ResourceNodeTypes.Cell, node.ResourceType);
        Assert.Equal(CellName, node.ResourceId);
        Assert.Same(Operations.Read, requirement);

        var body = JsonSerializer.Serialize(collection);
        Assert.DoesNotContain("payload", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ListParkedJobsAsync_WhenTheCallerLacksAuthority_ReturnsForbiddenWithoutReadingTheStore()
    {
        SetupCellAuthority(holdsAuthority: false, []);

        var result = await Handler.ListParkedJobsAsync(
            CreateHttpContext(authenticated: true),
            cursor: null,
            limit: null,
            CancellationToken.None
        );

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.Equal(
            "The caller is not authorized for this operation.",
            problem.ProblemDetails.Detail
        );
    }

    [Fact]
    public async Task ListParkedJobsAsync_WhenTheCallerIsAnonymous_ReturnsAuthenticationRequired()
    {
        SetupCellAuthority(holdsAuthority: false, []);

        var result = await Handler.ListParkedJobsAsync(
            CreateHttpContext(authenticated: false),
            cursor: null,
            limit: null,
            CancellationToken.None
        );

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, problem.StatusCode);
        Assert.Equal("Authentication is required.", problem.ProblemDetails.Detail);
    }

    #endregion

    #region RetryParkedJobAsync Tests

    [Fact]
    public async Task RetryParkedJobAsync_WhenTheJobIsParked_ReturnsNoContent()
    {
        var jobId = Guid.CreateVersion7();
        var asked = new List<(ResourceNode, IAuthorizationRequirement)>();
        SetupCellAuthority(holdsAuthority: true, asked);
        SetupStore();
        MockJobStore
            .Setup(x => x.RetryParkedAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .Verifiable();

        var result = await Handler.RetryParkedJobAsync(
            CreateHttpContext(authenticated: true),
            Identify(jobId),
            CancellationToken.None
        );

        Assert.IsType<NoContent>(result);
        var (node, requirement) = Assert.Single(asked);
        Assert.Equal(ResourceNodeTypes.Cell, node.ResourceType);
        Assert.Equal(CellName, node.ResourceId);
        Assert.Same(Operations.Update, requirement);
    }

    [Fact]
    public async Task RetryParkedJobAsync_WhenNoParkedJobHasTheIdentifier_ReturnsNotFound()
    {
        var jobId = Guid.CreateVersion7();
        SetupCellAuthority(holdsAuthority: true, []);
        SetupStore();
        MockJobStore
            .Setup(x => x.RetryParkedAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .Verifiable();

        var result = await Handler.RetryParkedJobAsync(
            CreateHttpContext(authenticated: true),
            Identify(jobId),
            CancellationToken.None
        );

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
        Assert.Equal("The resource does not exist.", problem.ProblemDetails.Detail);
    }

    [Fact]
    public async Task RetryParkedJobAsync_WhenTheIdentifierIsNotOneTheCellIssued_ReturnsNotFoundWithoutReadingTheStore()
    {
        SetupCellAuthority(holdsAuthority: true, []);

        var result = await Handler.RetryParkedJobAsync(
            CreateHttpContext(authenticated: true),
            "not-an-identifier",
            CancellationToken.None
        );

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
        Assert.Equal("The resource does not exist.", problem.ProblemDetails.Detail);
    }

    [Theory]
    [InlineData("not-an-identifier")]
    [InlineData("")]
    public async Task RetryParkedJobAsync_WhenTheCallerLacksAuthority_ReturnsForbiddenForAnyIdentifier(
        string jobId
    )
    {
        SetupCellAuthority(holdsAuthority: false, []);

        var result = await Handler.RetryParkedJobAsync(
            CreateHttpContext(authenticated: true),
            jobId,
            CancellationToken.None
        );

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.Equal(
            "The caller is not authorized for this operation.",
            problem.ProblemDetails.Detail
        );
    }

    #endregion

    #region DiscardParkedJobAsync Tests

    [Fact]
    public async Task DiscardParkedJobAsync_WhenTheJobIsParked_ReturnsNoContent()
    {
        var jobId = Guid.CreateVersion7();
        var asked = new List<(ResourceNode, IAuthorizationRequirement)>();
        SetupCellAuthority(holdsAuthority: true, asked);
        SetupStore();
        MockJobStore
            .Setup(x => x.DiscardParkedAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .Verifiable();

        var result = await Handler.DiscardParkedJobAsync(
            CreateHttpContext(authenticated: true),
            Identify(jobId),
            CancellationToken.None
        );

        Assert.IsType<NoContent>(result);
        var (node, requirement) = Assert.Single(asked);
        Assert.Equal(ResourceNodeTypes.Cell, node.ResourceType);
        Assert.Equal(CellName, node.ResourceId);
        Assert.Same(Operations.Delete, requirement);
    }

    [Fact]
    public async Task DiscardParkedJobAsync_WhenNoParkedJobHasTheIdentifier_ReturnsNotFound()
    {
        var jobId = Guid.CreateVersion7();
        SetupCellAuthority(holdsAuthority: true, []);
        SetupStore();
        MockJobStore
            .Setup(x => x.DiscardParkedAsync(jobId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .Verifiable();

        var result = await Handler.DiscardParkedJobAsync(
            CreateHttpContext(authenticated: true),
            Identify(jobId),
            CancellationToken.None
        );

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
        Assert.Equal("The resource does not exist.", problem.ProblemDetails.Detail);
    }

    [Fact]
    public async Task DiscardParkedJobAsync_WhenTheCallerLacksAuthority_ReturnsForbiddenWithoutReadingTheStore()
    {
        SetupCellAuthority(holdsAuthority: false, []);

        var result = await Handler.DiscardParkedJobAsync(
            CreateHttpContext(authenticated: true),
            Identify(Guid.CreateVersion7()),
            CancellationToken.None
        );

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
        Assert.Equal(
            "The caller is not authorized for this operation.",
            problem.ProblemDetails.Detail
        );
    }

    #endregion
}
