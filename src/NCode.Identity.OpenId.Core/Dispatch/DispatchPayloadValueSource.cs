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
    private const int PageSize = 100;

    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    private ISecretProtectorProvider ProtectorProvider { get; } = protectorProvider;

    private ILogger<DispatchPayloadValueSource> Logger { get; } = logger;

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
                string rewritten;
                try
                {
                    var context = SecretProtectionContext.ForDispatchJobPayload(item.JobId);
                    rewritten = protector.RewrapToString(item.ProtectedPayload, context);
                }
                catch (CryptographicException exception)
                {
                    // The job's id is logged and never its payload.
                    failed++;
                    var recordId = item.JobId.ToString("D");
                    Logger.ProtectedValueRewrapFailed(exception, owner, recordId);
                    continue;
                }

                // A job that was delivered, or rewrapped by another pass, since the page was read keeps what it holds.
                if (
                    await store.UpdateProtectedPayloadAsync(
                        item.JobId,
                        item.ProtectedPayload,
                        rewritten,
                        cancellationToken
                    )
                )
                {
                    rewrapped++;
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
        var found = new HashSet<Guid>();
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

    private string[] GetPrefixes(IReadOnlySet<Guid> masterKeyIds) =>
        [.. masterKeyIds.Select(ProtectorProvider.GetMasterKeyIdPrefix)];

    // The prefix only narrows the rows, so the key is confirmed from the payload itself.
    private bool NamesKey(DispatchJobPayload item, IReadOnlySet<Guid> masterKeyIds) =>
        ProtectorProvider.TryReadMasterKeyId(item.ProtectedPayload, out var keyId)
        && masterKeyIds.Contains(keyId);
}
