// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Logging;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Dispatch;

/// <summary>
/// Finds the payloads of the dispatched jobs that master keys protect, so that a rotation rewraps them and a retired
/// master key is destroyed only once no pending or parked job names it. A job's payload is protected under the key of
/// its owner, its tenant or the platform, so a tenant owner and the platform owner hold jobs and no other owner does. A
/// rewrapped payload replaces a row's payload only while the row still holds the payload that was read, so a job that
/// was delivered meanwhile keeps no payload, and a payload that cannot be rewrapped is counted failed and keeps its
/// key.
/// </summary>
// See ADR-1407 and ADR-1558.
internal sealed class DispatchPayloadValueSource(
    IStoreManagerFactory storeManagerFactory,
    ISecretProtectorProvider protectorProvider,
    ILogger<DispatchPayloadValueSource> logger
) : IProtectedValueSource
{
    /// <summary>
    /// Gets the number of jobs whose payloads one page reads.
    /// </summary>
    private const int PageSize = 100;

    /// <summary>
    /// Gets the tenant whose jobs an owner holds, <see langword="null"/> for the platform.
    /// </summary>
    /// <param name="owner">The owner.</param>
    /// <param name="tenantId">The identifier of the owner's tenant, or <see langword="null"/> for the platform.</param>
    /// <returns><see langword="true"/> when the owner can hold jobs; otherwise, <see langword="false"/>.</returns>
    private static bool TryGetJobTenant(SecretOwner owner, out string? tenantId)
    {
        tenantId = owner.TenantId;
        return tenantId is not null
            || string.Equals(
                owner.OwnerType,
                SecretOwnerTypes.Platform,
                StringComparison.OrdinalIgnoreCase
            );
    }

    /// <summary>
    /// Gets the factory of the store managers through which each page of payloads is read and written.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the provider of the protectors that rewrap the payloads and read the master key that each payload names.
    /// </summary>
    private ISecretProtectorProvider ProtectorProvider { get; } = protectorProvider;

    /// <summary>
    /// Gets the logger that records each page and each job whose payload keeps its master key.
    /// </summary>
    private ILogger<DispatchPayloadValueSource> Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask<ProtectedValueRewrapResult> RewrapAsync(
        SecretOwner owner,
        IReadOnlySet<Guid> masterKeyIds,
        CancellationToken cancellationToken
    )
    {
        if (masterKeyIds.Count == 0 || !TryGetJobTenant(owner, out var tenantId))
            return ProtectedValueRewrapResult.None;

        var prefixes = GetPrefixes(masterKeyIds);

        var rewrapped = 0;
        var failed = 0;
        string? cursor = null;
        do
        {
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<IDispatchJobStore>();
            var pageRequest = new PageRequest { Limit = PageSize, Cursor = cursor };
            var page = await store.GetProtectedPayloadPageAsync(
                tenantId,
                prefixes,
                pageRequest,
                cancellationToken
            );
            cursor = page.NextCursor;

            var matching = page.Items.Where(item => NamesKey(item, masterKeyIds)).ToList();
            if (matching.Count == 0)
                continue;

            ISecretProtector protector;
            try
            {
                // One protector per page, which loads the retired keys that the payloads name.
                var matchingPayloads = matching.Select(item => item.ProtectedPayload);
                protector = await ProtectorProvider.GetProtectorAsync(
                    owner,
                    [.. matchingPayloads],
                    cancellationToken
                );
            }
            catch (CryptographicException exception)
            {
                // A master key that a payload names is gone, so none of the page can be read.
                failed += matching.Count;
                Logger.ProtectedValuePageUnreadable(exception, owner);
                continue;
            }

            foreach (var item in matching)
            {
                try
                {
                    var context = SecretProtectionContext.ForDispatchJobPayload(item.JobId);
                    var rewritten = protector.RewrapToString(item.ProtectedPayload, context);

                    // A job that was delivered, or rewrapped by another pass, since the page was read keeps what it
                    // holds.
                    var updated = await store.UpdateProtectedPayloadAsync(
                        item.JobId,
                        item.ProtectedPayload,
                        rewritten,
                        cancellationToken
                    );
                    if (updated)
                        rewrapped++;
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // A job whose payload cannot be rewrapped or whose row cannot be written keeps its master key, and
                    // the pass goes on to the next job. The job's id is logged and never its payload.
                    failed++;
                    var recordId = item.JobId.ToString("D");
                    Logger.ProtectedValueRewrapFailed(exception, owner, recordId);
                }
            }
        } while (cursor is not null);

        return new ProtectedValueRewrapResult(rewrapped, failed);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlySet<Guid>> FindReferencedAsync(
        SecretOwner owner,
        IReadOnlySet<Guid> masterKeyIds,
        CancellationToken cancellationToken
    )
    {
        var found = new HashSet<Guid>(masterKeyIds.Count);
        if (masterKeyIds.Count == 0 || !TryGetJobTenant(owner, out var tenantId))
            return found;

        var prefixes = GetPrefixes(masterKeyIds);

        string? cursor = null;
        do
        {
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<IDispatchJobStore>();
            var pageRequest = new PageRequest { Limit = PageSize, Cursor = cursor };
            var page = await store.GetProtectedPayloadPageAsync(
                tenantId,
                prefixes,
                pageRequest,
                cancellationToken
            );

            foreach (var item in page.Items)
            {
                if (
                    ProtectorProvider.TryReadMasterKeyId(item.ProtectedPayload, out var keyId)
                    && masterKeyIds.Contains(keyId)
                )
                {
                    found.Add(keyId);
                }
            }

            if (found.Count == masterKeyIds.Count)
                break;

            cursor = page.NextCursor;
        } while (cursor is not null);

        return found;
    }

    /// <summary>
    /// Gets the prefix that a payload under each master key starts with, which narrows the rows that a page reads.
    /// </summary>
    /// <param name="masterKeyIds">The identifiers of the master keys.</param>
    /// <returns>One prefix for each master key.</returns>
    private string[] GetPrefixes(IReadOnlySet<Guid> masterKeyIds) =>
        [.. masterKeyIds.Select(ProtectorProvider.GetMasterKeyIdPrefix)];

    /// <summary>
    /// Determines whether a job's payload names one of the master keys.
    /// </summary>
    /// <param name="item">The job's payload.</param>
    /// <param name="masterKeyIds">The identifiers of the master keys.</param>
    /// <returns><see langword="true"/> when the payload names one of the keys; otherwise,
    /// <see langword="false"/>.</returns>
    // The prefix only narrows the rows, so the key is confirmed from the payload itself.
    private bool NamesKey(DispatchJobPayload item, IReadOnlySet<Guid> masterKeyIds) =>
        ProtectorProvider.TryReadMasterKeyId(item.ProtectedPayload, out var keyId)
        && masterKeyIds.Contains(keyId);
}
