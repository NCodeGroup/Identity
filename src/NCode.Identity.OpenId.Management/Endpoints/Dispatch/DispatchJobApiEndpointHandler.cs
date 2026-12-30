// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using NCode.Identity.Cryptography;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.GlobalDirectory;
using NCode.Identity.OpenId.Management.Contracts;
using NCode.Identity.OpenId.Management.Contracts.Dispatch;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.OpenId.Management.Endpoints.Dispatch;

/*

GET    api/dispatch/jobs
POST   api/dispatch/jobs/{jobId}/retry
DELETE api/dispatch/jobs/{jobId}

*/

/// <summary>
/// Provides the API endpoints that list the parked dispatch jobs of the cell serving the request, and retry or discard
/// one. A job's payload never leaves the cell, so no response carries it. Every route is authorized at the cell's node
/// before it reads, where a <c>CellAdmin</c> or a <c>GlobalAdmin</c> holds the operation, so a caller without authority
/// learns nothing about a job, whatever identifier it names. They are mapped on every cell.
/// </summary>
// See ADR-1558 (decision 9) and ADR-1424.
internal class DispatchJobApiEndpointHandler(
    IStoreManagerFactory storeManagerFactory,
    IAuthorizationService authorizationService,
    ICryptoService cryptoService,
    IPageCursorProtector cursorProtector,
    IOptions<CellOptions> cellOptions
) : BaseApiEndpointHandler, IEndpointProvider
{
    /// <summary>
    /// The cursor collection that binds a job's identifier to the jobs, so it names no other resource.
    /// </summary>
    private const string IdentifierCollection = "DispatchJobId";

    /// <summary>
    /// Gets the factory of the store managers that read and change the cell's jobs.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the protector that turns a job's surrogate key into the opaque identifier a caller sees, and back.
    /// </summary>
    private IPageCursorProtector CursorProtector { get; } = cursorProtector;

    /// <summary>
    /// Gets the options of the cell whose node authorizes every route.
    /// </summary>
    private CellOptions CellOptions { get; } = cellOptions.Value;

    /// <inheritdoc />
    protected override IAuthorizationService AuthorizationService { get; } = authorizationService;

    /// <inheritdoc />
    protected override ICryptoService CryptoService { get; } = cryptoService;

    /// <inheritdoc />
    public void Map(IEndpointRouteBuilder endpoints)
    {
        var jobs = endpoints
            .MapGroup("/dispatch/jobs")
            .WithTags(OpenIdConstants.EndpointTags.Platform)
            .AddEndpointFilter<RouteGroupBuilder, ControlPlaneScopeEndpointFilter>();

        jobs.MapGet("", ListParkedJobsAsync)
            .Produces<CollectionResource<DispatchJobResource>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        jobs.MapPost("/{jobId}/retry", RetryParkedJobAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        jobs.MapDelete("/{jobId}", DiscardParkedJobAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// Lists the parked dispatch jobs of the cell, in the order they were written, without their payloads.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="cursor">The opaque continuation token from a previous page, or <c>null</c> for the first
    /// page.</param>
    /// <param name="limit">The maximum number of jobs to return on the page.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="200">A page of the parked jobs.</response>
    [EndpointName("api/dispatch/jobs/list")]
    internal virtual async ValueTask<IResult> ListParkedJobsAsync(
        HttpContext httpContext,
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        CancellationToken cancellationToken
    )
    {
        var effectiveLimit = NormalizeLimit(limit);

        var authorizationFailure = await GetCellAuthorizationFailureAsync(
            httpContext,
            Operations.Read,
            cancellationToken
        );
        if (authorizationFailure is not null)
            return authorizationFailure;

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IDispatchJobStore>();
        var pageRequest = new PageRequest { Cursor = cursor, Limit = effectiveLimit };
        var page = await store.GetParkedPageAsync(pageRequest, cancellationToken);
        var items = page.Items.Select(ToResource).ToList();
        var collection = new CollectionResource<DispatchJobResource>
        {
            Items = items,
            ContinuationToken = page.NextCursor,
        };
        return TypedResults.Json(collection);
    }

    /// <summary>
    /// Returns a parked dispatch job to pending with its attempts reset, so a drainer claims it again at once.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="jobId">The identifier that the list gave the job.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="204">The job is pending again.</response>
    /// <response code="404">No parked job has the identifier.</response>
    [EndpointName("api/dispatch/jobs/retry")]
    internal virtual async ValueTask<IResult> RetryParkedJobAsync(
        HttpContext httpContext,
        [FromRoute] string jobId,
        CancellationToken cancellationToken
    ) =>
        await ChangeParkedJobAsync(
            httpContext,
            Operations.Update,
            jobId,
            (store, id, token) => store.RetryParkedAsync(id, token),
            cancellationToken
        );

    /// <summary>
    /// Discards a parked dispatch job, which erases its payload with it.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="jobId">The identifier that the list gave the job.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="204">The job and its payload are erased.</response>
    /// <response code="404">No parked job has the identifier.</response>
    [EndpointName("api/dispatch/jobs/discard")]
    internal virtual async ValueTask<IResult> DiscardParkedJobAsync(
        HttpContext httpContext,
        [FromRoute] string jobId,
        CancellationToken cancellationToken
    ) =>
        await ChangeParkedJobAsync(
            httpContext,
            Operations.Delete,
            jobId,
            (store, id, token) => store.DiscardParkedAsync(id, token),
            cancellationToken
        );

    /// <summary>
    /// Authorizes the caller at the cell's node, and only then reads the identifier and changes the job it names. The
    /// change is one conditional statement on the job's parked state, so a drainer never races it, and it answers
    /// <c>404</c> when it changed nothing.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="requirement">The operation the caller must hold at the cell's node.</param>
    /// <param name="jobId">The identifier that the list gave the job.</param>
    /// <param name="changeAsync">The change to make, which returns <see langword="false"/> when no parked job has the
    /// identifier.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <c>204</c> result when the job changed, the <c>404</c> problem when no parked job has the
    /// identifier, or the authorization failure.</returns>
    private async ValueTask<IResult> ChangeParkedJobAsync(
        HttpContext httpContext,
        IAuthorizationRequirement requirement,
        string jobId,
        Func<IDispatchJobStore, Guid, CancellationToken, ValueTask<bool>> changeAsync,
        CancellationToken cancellationToken
    )
    {
        // The identifier is read only once the caller holds authority, so a caller without it gets the shared forbidden
        // answer for any identifier.
        var authorizationFailure = await GetCellAuthorizationFailureAsync(
            httpContext,
            requirement,
            cancellationToken
        );
        if (authorizationFailure is not null)
            return authorizationFailure;

        var id = CursorProtector.UnprotectKey(IdentifierCollection, jobId);
        if (id is not { } jobKey)
            return ManagementProblems.ResourceNotFound();

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IDispatchJobStore>();
        var changed = await changeAsync(store, jobKey, cancellationToken);
        return changed ? TypedResults.NoContent() : ManagementProblems.ResourceNotFound();
    }

    /// <summary>
    /// Authorizes the caller to hold an operation at the cell's node.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="requirement">The operation the caller must hold.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <c>401</c> or <c>403</c> result when the caller is not authorized; otherwise <c>null</c>.</returns>
    private ValueTask<IResult?> GetCellAuthorizationFailureAsync(
        HttpContext httpContext,
        IAuthorizationRequirement requirement,
        CancellationToken cancellationToken
    )
    {
        var cellNode = GetCellNode(httpContext, CellOptions.Name);
        return GetAuthorizationFailureAsync(httpContext, cellNode, requirement, cancellationToken);
    }

    /// <summary>
    /// Maps a parked job to its resource, which carries no payload and names the job by its opaque identifier.
    /// </summary>
    /// <param name="job">The <see cref="ParkedDispatchJob"/> to map.</param>
    /// <returns>The <see cref="DispatchJobResource"/>.</returns>
    private DispatchJobResource ToResource(ParkedDispatchJob job) =>
        new()
        {
            Id = CursorProtector.ProtectKey(IdentifierCollection, job.Id),
            Kind = job.Kind,
            TenantId = job.TenantId,
            Attempts = job.Attempts,
            LastFailureType = job.LastFailure?.ExceptionType,
            LastFailureEventId = job.LastFailure?.EventId,
            CreatedWhen = job.CreatedWhen,
            ParkedWhen = job.ParkedWhen,
        };
}
