// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch.Entities;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch.Stores;

/// <summary>
/// Provides a default implementation of <see cref="IDispatchJobStore"/> that uses Entity Framework Core and the
/// PostgreSQL claim statement for persistence.
/// </summary>
/// <remarks>
/// <see cref="AddAsync"/> does not save changes: the caller's store manager commits them. The claim, completion, retry
/// and park run at once on the context's connection, on the database's clock.
/// </remarks>
// See ADR-1558.
internal sealed class DispatchJobStore(
    IStoreProvider storeProvider,
    IPageCursorProtector cursorProtector,
    IEnumerable<IDispatchCoordinator> coordinators,
    TimeProvider timeProvider,
    OpenIdDbContext dbContext
) : IDispatchJobStore
{
    /// <summary>
    /// The statement that claims the due pending jobs of the given kinds, skipping the rows another claim locks, and
    /// returns the columns <see cref="Map"/> reads, in its order.
    /// </summary>
    private const string ClaimSql = $"""
        UPDATE "DispatchJobs" AS job
        SET "ClaimOwner" = @owner, "ClaimToken" = @token, "ClaimExpiresWhen" = now() + @duration,
            "Attempts" = job."Attempts" + 1
        FROM (
            SELECT candidate."Id" FROM "DispatchJobs" AS candidate
            WHERE candidate."State" = '{DispatchJobStates.Pending}' AND candidate."DueWhen" <= now()
              AND (candidate."ClaimExpiresWhen" IS NULL OR candidate."ClaimExpiresWhen" <= now())
              AND candidate."Kind" = ANY (@kinds)
            ORDER BY candidate."DueWhen"
            LIMIT @limit
            FOR UPDATE SKIP LOCKED
        ) AS picked
        WHERE job."Id" = picked."Id"
        RETURNING job."Id", job."Kind", job."TenantId", job."ProtectedPayload", job."Attempts", job."MaxAttempts",
            job."InitialBackoff", job."BackoffFactor", job."MaxBackoff", job."DueWhen", job."CreatedWhen"
        """;

    /// <summary>
    /// The statement that counts the pending and parked jobs and reads the age of the oldest pending job on the
    /// database's clock, in the columns <see cref="GetBacklogAsync"/> reads. The oldest job is the first row of the
    /// index on the state and the creation time.
    /// </summary>
    private const string BacklogSql = $"""
        SELECT
            (SELECT COUNT(*) FROM "DispatchJobs" WHERE "State" = '{DispatchJobStates.Pending}'),
            (SELECT COUNT(*) FROM "DispatchJobs" WHERE "State" = '{DispatchJobStates.Parked}'),
            (SELECT EXTRACT(EPOCH FROM (now() - oldest."CreatedWhen"))::double precision
             FROM "DispatchJobs" AS oldest
             WHERE oldest."State" = '{DispatchJobStates.Pending}'
             ORDER BY oldest."CreatedWhen"
             LIMIT 1)
        """;

    /// <summary>
    /// The name of the collection that the cursors of the parked job pages are bound to.
    /// </summary>
    private const string CursorCollection = nameof(DispatchJobEntity);

    /// <summary>
    /// The name of the collection that the cursors of the protected payload pages are bound to.
    /// </summary>
    private const string PayloadCursorCollection = nameof(DispatchJobPayload);

    /// <summary>
    /// Adds a parameter to a command.
    /// </summary>
    /// <param name="command">The command that takes the parameter.</param>
    /// <param name="name">The name of the parameter, without its prefix.</param>
    /// <param name="value">The value of the parameter.</param>
    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    /// <summary>
    /// Reads a claimed job from a row that <see cref="ClaimSql"/> returns, by the position of each column it returns.
    /// </summary>
    /// <param name="reader">The reader positioned on the row.</param>
    /// <param name="claimToken">The token of the claim that took the row.</param>
    /// <returns>The claimed job.</returns>
    private static ClaimedDispatchJob Map(DbDataReader reader, Guid claimToken)
    {
        var options = new DispatchOptions
        {
            MaxAttempts = reader.GetInt32(5),
            InitialBackoff = reader.GetFieldValue<TimeSpan>(6),
            BackoffFactor = reader.GetDouble(7),
            MaxBackoff = reader.GetFieldValue<TimeSpan>(8),
        };

        var tenantId = reader.IsDBNull(2) ? null : reader.GetString(2);
        var protectedPayload = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
        var record = new DispatchJobRecord
        {
            Id = reader.GetGuid(0),
            Kind = reader.GetString(1),
            TenantId = tenantId,
            ProtectedPayload = protectedPayload,
            Options = options,
            DueWhen = reader.GetFieldValue<DateTimeOffset>(9),
            CreatedWhen = reader.GetFieldValue<DateTimeOffset>(10),
        };

        return new ClaimedDispatchJob
        {
            Job = record,
            Attempt = reader.GetInt32(4),
            ClaimToken = claimToken,
        };
    }

    /// <summary>
    /// Gets the provider of the other stores of the unit of work.
    /// </summary>
    private IStoreProvider StoreProvider { get; } = storeProvider;

    /// <summary>
    /// Gets the protector of the continuation cursors of the parked job pages.
    /// </summary>
    private IPageCursorProtector CursorProtector { get; } = cursorProtector;

    /// <summary>
    /// Gets the coordinator that tells the drainers that a job is due, or <see langword="null"/> when none is
    /// registered.
    /// </summary>
    private IDispatchCoordinator? Coordinator { get; } = coordinators.LastOrDefault();

    /// <summary>
    /// Gets the clock that bounds the publication of a wake.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the context whose model holds the <c>DispatchJobs</c> table.
    /// </summary>
    private OpenIdDbContext DbContext { get; } = dbContext;

    /// <inheritdoc />
    public object? GetService(Type serviceType) => StoreProvider.GetService(serviceType);

    /// <inheritdoc />
    public TStore GetStore<TStore>()
        where TStore : IStore => StoreProvider.GetStore<TStore>();

    /// <inheritdoc />
    public ValueTask AddAsync(DispatchJobRecord job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        var options = job.Options;
        var entity = new DispatchJobEntity
        {
            Id = job.Id,
            Kind = job.Kind,
            TenantId = job.TenantId,
            ProtectedPayload = job.ProtectedPayload,
            State = DispatchJobStates.Pending,
            Attempts = 0,
            MaxAttempts = options.MaxAttempts,
            InitialBackoff = options.InitialBackoff,
            BackoffFactor = options.BackoffFactor,
            MaxBackoff = options.MaxBackoff,
            DueWhen = job.DueWhen,
            CreatedWhen = job.CreatedWhen,
        };

        var set = DbContext.Set<DispatchJobEntity>();
        set.Add(entity);

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ClaimedDispatchJob>> ClaimAsync(
        DispatchJobClaim claim,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(claim);

        var database = DbContext.Database;
        await database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = ClaimSql;
            command.Transaction = database.CurrentTransaction?.GetDbTransaction();

            var kinds = claim.Kinds.ToArray();
            AddParameter(command, "owner", claim.Owner);
            AddParameter(command, "token", claim.Token);
            AddParameter(command, "duration", claim.Duration);
            AddParameter(command, "kinds", kinds);
            AddParameter(command, "limit", claim.Limit);

            var claimed = new List<ClaimedDispatchJob>(claim.Limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var job = Map(reader, claim.Token);
                claimed.Add(job);
            }

            return claimed;
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> CompleteAsync(
        Guid jobId,
        Guid claimToken,
        CancellationToken cancellationToken
    )
    {
        var rows = await DbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE "DispatchJobs"
            SET "State" = {DispatchJobStates.Delivered}, "ProtectedPayload" = NULL, "CompletedWhen" = now(),
                "ClaimOwner" = NULL, "ClaimToken" = NULL, "ClaimExpiresWhen" = NULL
            WHERE "Id" = {jobId} AND "ClaimToken" = {claimToken} AND "State" = {DispatchJobStates.Pending}
            """,
            cancellationToken
        );
        return rows == 1;
    }

    /// <inheritdoc />
    public async ValueTask<bool> RetryAsync(
        Guid jobId,
        Guid claimToken,
        TimeSpan delay,
        DispatchJobFailure failure,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(failure);

        var failureType = failure.ExceptionType;
        var failureEventId = failure.EventId;
        var rows = await DbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE "DispatchJobs"
            SET "DueWhen" = now() + {delay}, "LastFailureType" = {failureType}, "LastFailureEventId" = {failureEventId},
                "ClaimOwner" = NULL, "ClaimToken" = NULL, "ClaimExpiresWhen" = NULL
            WHERE "Id" = {jobId} AND "ClaimToken" = {claimToken} AND "State" = {DispatchJobStates.Pending}
            """,
            cancellationToken
        );
        return rows == 1;
    }

    /// <inheritdoc />
    public async ValueTask<bool> ParkAsync(
        Guid jobId,
        Guid claimToken,
        DispatchJobFailure failure,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(failure);

        var failureType = failure.ExceptionType;
        var failureEventId = failure.EventId;
        var rows = await DbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE "DispatchJobs"
            SET "State" = {DispatchJobStates.Parked}, "CompletedWhen" = now(),
                "LastFailureType" = {failureType}, "LastFailureEventId" = {failureEventId},
                "ClaimOwner" = NULL, "ClaimToken" = NULL, "ClaimExpiresWhen" = NULL
            WHERE "Id" = {jobId} AND "ClaimToken" = {claimToken} AND "State" = {DispatchJobStates.Pending}
            """,
            cancellationToken
        );
        return rows == 1;
    }

    /// <inheritdoc />
    public async ValueTask<int> ReleaseOwnerAsync(string owner, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);

        return await DbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE "DispatchJobs"
            SET "ClaimOwner" = NULL, "ClaimToken" = NULL, "ClaimExpiresWhen" = NULL
            WHERE "ClaimOwner" = {owner} AND "State" = {DispatchJobStates.Pending}
            """,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<bool> DeferAsync(
        Guid jobId,
        Guid claimToken,
        TimeSpan delay,
        CancellationToken cancellationToken
    )
    {
        var rows = await DbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE "DispatchJobs"
            SET "DueWhen" = now() + {delay}, "Attempts" = GREATEST("Attempts" - 1, 0),
                "ClaimOwner" = NULL, "ClaimToken" = NULL, "ClaimExpiresWhen" = NULL
            WHERE "Id" = {jobId} AND "ClaimToken" = {claimToken} AND "State" = {DispatchJobStates.Pending}
            """,
            cancellationToken
        );
        return rows == 1;
    }

    /// <inheritdoc />
    public async ValueTask<DispatchBacklog> GetBacklogAsync(CancellationToken cancellationToken)
    {
        var database = DbContext.Database;
        await database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = BacklogSql;
            command.Transaction = database.CurrentTransaction?.GetDbTransaction();

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);

            var pending = reader.GetInt64(0);
            var parked = reader.GetInt64(1);
            TimeSpan? oldestAge = null;
            if (!reader.IsDBNull(2))
            {
                var seconds = reader.GetDouble(2);
                oldestAge = TimeSpan.FromSeconds(seconds);
            }

            return new DispatchBacklog
            {
                Pending = pending,
                OldestPendingAge = oldestAge,
                Parked = parked,
            };
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }

    /// <inheritdoc />
    public async ValueTask<int> PruneDeliveredAsync(
        TimeSpan retention,
        int limit,
        CancellationToken cancellationToken
    )
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        return await DbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM "DispatchJobs"
            WHERE "Id" IN (
                SELECT candidate."Id" FROM "DispatchJobs" AS candidate
                WHERE candidate."State" = {DispatchJobStates.Delivered}
                  AND candidate."CompletedWhen" < now() - {retention}
                ORDER BY candidate."CompletedWhen"
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED
            )
            """,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<PagedResult<ParkedDispatchJob>> GetParkedPageAsync(
        PageRequest page,
        CancellationToken cancellationToken
    )
    {
        var afterId = CursorProtector.UnprotectKey(CursorCollection, page.Cursor);
        var query = DbContext
            .Set<DispatchJobEntity>()
            .AsNoTracking()
            .Where(entity => entity.State == DispatchJobStates.Parked);
        if (afterId is { } after)
        {
            query = query.Where(entity => entity.Id > after);
        }

        // The payload is never selected, and a fetch of one extra row signals that another page exists.
        var rows = await query
            .OrderBy(entity => entity.Id)
            .Select(entity => new
            {
                entity.Id,
                entity.Kind,
                entity.TenantId,
                entity.Attempts,
                entity.LastFailureType,
                entity.LastFailureEventId,
                entity.CreatedWhen,
                entity.CompletedWhen,
            })
            .Take(page.Limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > page.Limit;
        var count = hasMore ? page.Limit : rows.Count;
        var items = new List<ParkedDispatchJob>(count);
        foreach (var row in rows.Take(count))
        {
            DispatchJobFailure? failure = null;
            if (row.LastFailureType is not null && row.LastFailureEventId is { } eventId)
            {
                failure = new DispatchJobFailure
                {
                    ExceptionType = row.LastFailureType,
                    EventId = eventId,
                };
            }

            // Parking sets the completion time of the row, so a parked row always has one.
            var parkedWhen =
                row.CompletedWhen
                ?? throw new InvalidOperationException("A parked job has no parking time.");
            var job = new ParkedDispatchJob
            {
                Id = row.Id,
                Kind = row.Kind,
                TenantId = row.TenantId,
                Attempts = row.Attempts,
                LastFailure = failure,
                CreatedWhen = row.CreatedWhen,
                ParkedWhen = parkedWhen,
            };
            items.Add(job);
        }

        var nextCursor = hasMore
            ? CursorProtector.ProtectKey(CursorCollection, rows[count - 1].Id)
            : null;
        return new PagedResult<ParkedDispatchJob> { Items = items, NextCursor = nextCursor };
    }

    /// <inheritdoc />
    public async ValueTask<bool> RetryParkedAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var rows = await DbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE "DispatchJobs"
            SET "State" = {DispatchJobStates.Pending}, "Attempts" = 0, "DueWhen" = now(), "CompletedWhen" = NULL,
                "ClaimOwner" = NULL, "ClaimToken" = NULL, "ClaimExpiresWhen" = NULL
            WHERE "Id" = {jobId} AND "State" = {DispatchJobStates.Parked}
            """,
            cancellationToken
        );
        if (rows != 1)
        {
            return false;
        }

        // The drainers are told that a job is due, which a lost wake delays by one poll interval.
        if (Coordinator is { } coordinator)
        {
            await PostCommitWork.RunAsync(TimeProvider, PublishAsync, coordinator);
        }

        return true;
    }

    /// <summary>
    /// Publishes the wake that follows the return of a parked job to pending.
    /// </summary>
    /// <param name="coordinator">The coordinator that tells the drainers.</param>
    /// <param name="cancellationToken">The token that bounds the publication.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private static ValueTask PublishAsync(
        IDispatchCoordinator coordinator,
        CancellationToken cancellationToken
    ) => coordinator.PublishWakeAsync(cancellationToken);

    /// <inheritdoc />
    public async ValueTask<bool> DiscardParkedAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var rows = await DbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM "DispatchJobs"
            WHERE "Id" = {jobId} AND "State" = {DispatchJobStates.Parked}
            """,
            cancellationToken
        );
        return rows == 1;
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasPendingAsync(
        string tenantId,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        return await DbContext
            .Set<DispatchJobEntity>()
            .AnyAsync(
                entity => entity.TenantId == tenantId && entity.State == DispatchJobStates.Pending,
                cancellationToken
            );
    }

    /// <inheritdoc />
    public async ValueTask<PagedResult<DispatchJobPayload>> GetProtectedPayloadPageAsync(
        string? tenantId,
        IReadOnlyCollection<string> payloadPrefixes,
        PageRequest page,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(payloadPrefixes);

        var prefixes = payloadPrefixes.ToList();
        if (prefixes.Count == 0 || prefixes[0].Length == 0)
        {
            throw new ArgumentException(
                "At least one non-empty prefix is required.",
                nameof(payloadPrefixes)
            );
        }

        var length = prefixes[0].Length;
        if (prefixes.Any(prefix => prefix.Length != length))
        {
            throw new ArgumentException(
                "The prefixes must all have the same length.",
                nameof(payloadPrefixes)
            );
        }

        var afterId = CursorProtector.UnprotectKey(PayloadCursorCollection, page.Cursor);
        var query = DbContext
            .Set<DispatchJobEntity>()
            .AsNoTracking()
            .Where(entity =>
                entity.TenantId == tenantId
                && entity.ProtectedPayload != null
                && entity.ProtectedPayload.Length >= length
                && prefixes.Contains(entity.ProtectedPayload.Substring(0, length))
            );
        if (afterId is { } after)
        {
            query = query.Where(entity => entity.Id > after);
        }

        // A fetch of one extra row signals that another page exists.
        var rows = await query
            .OrderBy(entity => entity.Id)
            .Select(entity => new { entity.Id, entity.ProtectedPayload })
            .Take(page.Limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > page.Limit;
        var count = hasMore ? page.Limit : rows.Count;
        var items = new List<DispatchJobPayload>(count);
        foreach (var row in rows.Take(count))
        {
            var protectedPayload =
                row.ProtectedPayload
                ?? throw new InvalidOperationException("A selected job has no payload.");
            var item = new DispatchJobPayload
            {
                JobId = row.Id,
                ProtectedPayload = protectedPayload,
            };
            items.Add(item);
        }

        var nextCursor = hasMore
            ? CursorProtector.ProtectKey(PayloadCursorCollection, rows[count - 1].Id)
            : null;
        return new PagedResult<DispatchJobPayload> { Items = items, NextCursor = nextCursor };
    }

    /// <inheritdoc />
    public async ValueTask<bool> UpdateProtectedPayloadAsync(
        Guid jobId,
        string currentPayload,
        string protectedPayload,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(currentPayload);
        ArgumentException.ThrowIfNullOrEmpty(protectedPayload);

        // The row changes only while it holds the payload that was read, so a completion that erased it since wins.
        var rows = await DbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE "DispatchJobs"
            SET "ProtectedPayload" = {protectedPayload}
            WHERE "Id" = {jobId} AND "ProtectedPayload" = {currentPayload}
            """,
            cancellationToken
        );
        return rows == 1;
    }
}
