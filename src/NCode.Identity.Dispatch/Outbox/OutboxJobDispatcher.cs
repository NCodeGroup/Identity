// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Json;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Provides the durable, outbox implementation of <see cref="IJobDispatcher"/>. Each dispatched job is written as a
/// pending row of the <see cref="IDispatchJobStore"/>, its payload protected under its owner's master key, in the unit
/// of work of the change it follows, so it commits with that change or not at all; the drainers of every replica
/// deliver it, which survives a process crash. A job whose type no kind names is refused.
/// </summary>
// See ADR-1558.
internal sealed class OutboxJobDispatcher(
    IStoreManagerFactory storeManagerFactory,
    IDispatchJobKindRegistry kindRegistry,
    IPersistedPayloadSerializer payloadSerializer,
    IDispatchPayloadProtector payloadProtector,
    IDispatchJobOwnerContext ownerContext,
    ISurrogateKeyGenerator keyGenerator,
    TimeProvider timeProvider
) : IJobDispatcher
{
    /// <summary>
    /// Gets the factory of the units of work that a dispatch without one of its own saves in.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the registry that finds the kind of each dispatched job.
    /// </summary>
    private IDispatchJobKindRegistry KindRegistry { get; } = kindRegistry;

    /// <summary>
    /// Gets the serializer of stored payloads.
    /// </summary>
    private IPersistedPayloadSerializer PayloadSerializer { get; } = payloadSerializer;

    /// <summary>
    /// Gets the protector of stored payloads.
    /// </summary>
    private IDispatchPayloadProtector PayloadProtector { get; } = payloadProtector;

    /// <summary>
    /// Gets the context that names the owner of a job dispatched now.
    /// </summary>
    private IDispatchJobOwnerContext OwnerContext { get; } = ownerContext;

    /// <summary>
    /// Gets the generator of the identifiers of jobs.
    /// </summary>
    private ISurrogateKeyGenerator KeyGenerator { get; } = keyGenerator;

    /// <summary>
    /// Gets the clock that dates jobs.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async ValueTask DispatchAsync<TJob>(
        TJob job,
        DispatchOptions? options = null,
        CancellationToken cancellationToken = default
    )
        where TJob : class, IDispatchJob
    {
        ArgumentNullException.ThrowIfNull(job);

        await using var unitOfWork = await StoreManagerFactory.CreateAsync(cancellationToken);
        await DispatchAsync(unitOfWork, job, options, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DispatchAsync<TJob>(
        IStoreManager unitOfWork,
        TJob job,
        DispatchOptions? options,
        CancellationToken cancellationToken
    )
        where TJob : class, IDispatchJob
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(job);

        // The job is refused now, while the caller can still roll back.
        var jobType = job.GetType();
        var kind = KindRegistry.GetKind(jobType);

        var id = KeyGenerator.CreateKey();
        var tenantId = OwnerContext.CurrentTenantId;
        var payload = kind.Serialize(job, PayloadSerializer);
        var protectedPayload = await PayloadProtector.ProtectAsync(
            tenantId,
            id,
            payload,
            cancellationToken
        );

        var now = TimeProvider.GetUtcNow();
        var record = new DispatchJobRecord
        {
            Id = id,
            Kind = kind.Name,
            TenantId = tenantId,
            ProtectedPayload = protectedPayload,
            Options = options ?? DispatchOptions.Default,
            DueWhen = now + (options?.Delay ?? TimeSpan.Zero),
            CreatedWhen = now,
        };

        var store = unitOfWork.GetStore<IDispatchJobStore>();
        await store.AddAsync(record, cancellationToken);
    }
}
