// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.SharedState;

namespace NCode.Identity.Bff.Sessions;

/// <summary>
/// The default <see cref="IBffSessionStore"/>, which keeps sessions and login transactions in NCode.Coordination
/// records and indexes the sessions in its sets, under the host's keyspace and the segment <c>bff</c>, and keeps
/// refresh leases in the shared-state value set.
/// </summary>
internal class DefaultBffSessionStore(
    IRecordService records,
    ISetService sets,
    IExpiringValueSet values,
    IOptions<CoordinationHostOptions> hostOptions,
    TimeProvider timeProvider
) : IBffSessionStore
{
    /// <summary>
    /// The number of sets that the sessions of one client are spread across, so that no set reaches the provider's
    /// limit on the members of a set.
    /// </summary>
    internal const int ClientIndexBuckets = 64;

    private Keyspace Keyspace { get; } = CreateKeyspace(hostOptions.Value);

    private static Keyspace CreateKeyspace(CoordinationHostOptions options) =>
        new(options.Cluster, [.. options.KeyspaceSegments, "bff"]);

    /// <summary>
    /// Encodes a refresh lease's owner token as UTF-8 into sensitive pooled memory that is zeroed when the returned
    /// lease is disposed. The bytes live in <see cref="ReadOnlyMemory{T}"/> because they cross an <c>await</c>.
    /// </summary>
    /// <param name="owner">The owner token to encode.</param>
    /// <param name="bytes">The owner token's UTF-8 bytes.</param>
    /// <returns>The lease that returns the memory to the pool.</returns>
    private static IDisposable RentOwnerBytes(string owner, out ReadOnlyMemory<byte> bytes)
    {
        var lease = SecureEncoding.UTF8.RentBytes(
            owner,
            isSensitive: true,
            out Memory<byte> buffer
        );
        bytes = buffer;
        return lease;
    }

    private static DateTimeOffset GetExpiresWhen(BffSessionMetadata metadata) =>
        metadata.IdleExpiresAt < metadata.AbsoluteExpiresAt
            ? metadata.IdleExpiresAt
            : metadata.AbsoluteExpiresAt;

    private static bool IsStoreFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is not BffStoreUnavailableException
        && (
            exception is not OperationCanceledException
            || !cancellationToken.IsCancellationRequested
        );

    private static BffStoreUnavailableException Unavailable(Exception exception) =>
        new("The BFF session store is unavailable.", exception);

    /// <summary>
    /// Writes a session's record value: the session's version as a big-endian 64-bit integer, then the envelope of
    /// <see cref="BffSessionRecordSerializer"/>.
    /// </summary>
    /// <param name="record">The session.</param>
    /// <returns>The record value.</returns>
    private static byte[] EncodeSession(BffSessionRecord record)
    {
        using var lease = BffSessionRecordSerializer.Serialize(
            record.Metadata,
            record.ProtectedPayload.Span,
            out var envelope
        );
        var value = new byte[sizeof(long) + envelope.Length];
        var versionSpan = value.AsSpan(0, sizeof(long));
        BinaryPrimitives.WriteInt64BigEndian(versionSpan, record.Version);
        var envelopeSpan = value.AsSpan(sizeof(long));
        envelope.Span.CopyTo(envelopeSpan);
        return value;
    }

    /// <summary>
    /// Reads a session's record value, returning <see langword="null"/> when it is malformed.
    /// </summary>
    /// <param name="storeKey">The key of the session.</param>
    /// <param name="value">The record value.</param>
    /// <returns>The session; or <see langword="null"/> when the value is malformed.</returns>
    private static BffSessionRecord? DecodeSession(string storeKey, ReadOnlyMemory<byte> value)
    {
        if (value.Length < sizeof(long))
            return null;

        var versionSpan = value.Span[..sizeof(long)];
        var version = BinaryPrimitives.ReadInt64BigEndian(versionSpan);
        var envelope = value[sizeof(long)..];
        if (
            !BffSessionRecordSerializer.TryDeserialize(
                envelope,
                out var metadata,
                out var protectedPayload
            )
        )
            return null;

        return new BffSessionRecord(storeKey, version, metadata, protectedPayload);
    }

    /// <summary>
    /// Gets the time to live that ends at <paramref name="expiresWhen"/>, or <see langword="null"/> when it has passed.
    /// </summary>
    private TimeToLive? GetTimeToLive(DateTimeOffset expiresWhen)
    {
        var now = timeProvider.GetUtcNow();
        return TimeToLive.TryCreateUntil(expiresWhen, now, TimeSpan.Zero, out var timeToLive)
            ? timeToLive
            : null;
    }

    private CoordinationKey SessionKey(string storeKey)
    {
        var segment = BffStoreKeys.Session(storeKey);
        return Keyspace.CreateKey(segment);
    }

    private CoordinationKey TransactionKey(string transactionKey)
    {
        var segment = BffStoreKeys.Transaction(transactionKey);
        return Keyspace.CreateKey(segment);
    }

    private CoordinationKey SessionIdIndexKey(string issuer, string sessionId)
    {
        var segment = BffStoreKeys.SessionIdIndex(issuer, sessionId);
        return Keyspace.CreateKey(segment);
    }

    private CoordinationKey SubjectIndexKey(string issuer, string subject)
    {
        var segment = BffStoreKeys.SubjectIndex(issuer, subject);
        return Keyspace.CreateKey(segment);
    }

    private CoordinationKey ClientIndexKey(BffSessionClient client, long bucket)
    {
        var segment = BffStoreKeys.ClientIndex(client);
        return Keyspace.CreateKey(segment, bucket);
    }

    private CoordinationKey ClientsIndexKey() => Keyspace.CreateKey(BffStoreKeys.ClientsIndex);

    private CoordinationKey ClientMemberValueKey(string member)
    {
        var segment = BffStoreKeys.ClientMemberValue(member);
        return Keyspace.CreateKey(segment);
    }

    // The first character of a store key, a base64url secret, spreads the sessions of a client across the buckets.
    private static long ClientIndexBucket(string storeKey) => storeKey[0] % ClientIndexBuckets;

    /// <inheritdoc />
    public async ValueTask<bool> TryCreateAsync(
        BffSessionRecord record,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var metadata = record.Metadata;
            var storeKey = record.StoreKey;
            var expiresWhen = GetExpiresWhen(metadata);
            if (GetTimeToLive(expiresWhen) is not { } timeToLive)
                return false;

            var key = SessionKey(storeKey);
            var value = EncodeSession(record);
            var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
            var created = await records.CreateAsync(
                key,
                value,
                lifetime,
                options: null,
                cancellationToken
            );
            if (!created.IsWritten)
                return false;

            if (GetTimeToLive(metadata.AbsoluteExpiresAt) is not { } memberTimeToLive)
                return true;

            if (metadata.SessionId is { Length: > 0 } sessionId)
            {
                var sessionIdIndex = SessionIdIndexKey(metadata.Issuer, sessionId);
                await sets.AddAsync(
                    sessionIdIndex,
                    storeKey,
                    memberTimeToLive,
                    options: null,
                    cancellationToken
                );
            }

            var subjectIndex = SubjectIndexKey(metadata.Issuer, metadata.Subject);
            await sets.AddAsync(
                subjectIndex,
                storeKey,
                memberTimeToLive,
                options: null,
                cancellationToken
            );

            var client = metadata.Client;
            var bucket = ClientIndexBucket(storeKey);
            var clientIndex = ClientIndexKey(client, bucket);
            await sets.AddAsync(
                clientIndex,
                storeKey,
                memberTimeToLive,
                options: null,
                cancellationToken
            );

            var member = BffStoreKeys.ClientMember(client, metadata.AbsoluteExpiresAt);
            var memberExpiresAt = BffStoreKeys.ClientMemberExpiresAt(metadata.AbsoluteExpiresAt);
            if (GetTimeToLive(memberExpiresAt) is not { } clientsTimeToLive)
                return true;

            using var clientLease = BffSessionClientSerializer.Serialize(
                client,
                out var clientValue
            );
            var memberValueKey = ClientMemberValueKey(member);
            var memberLifetime = RecordLifetime.ForTimeToLive(clientsTimeToLive);
            // A record that is already present holds the same client, so it stays.
            await records.CreateAsync(
                memberValueKey,
                clientValue,
                memberLifetime,
                options: null,
                cancellationToken
            );
            var clientsIndex = ClientsIndexKey();
            await sets.AddAsync(
                clientsIndex,
                member,
                clientsTimeToLive,
                options: null,
                cancellationToken
            );

            return true;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<BffSessionRecord?> GetAsync(
        string storeKey,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var key = SessionKey(storeKey);
            var stored = await records.ReadAsync(key, options: null, cancellationToken);
            return stored is null ? null : DecodeSession(storeKey, stored.Value);
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryReplaceAsync(
        BffSessionRecord record,
        long expectedVersion,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var expiresWhen = GetExpiresWhen(record.Metadata);
            if (GetTimeToLive(expiresWhen) is not { } timeToLive)
                return false;

            var key = SessionKey(record.StoreKey);
            var stored = await records.ReadAsync(key, options: null, cancellationToken);
            if (stored is null)
                return false;

            var current = DecodeSession(record.StoreKey, stored.Value);
            if (current is null || current.Version != expectedVersion)
                return false;

            // The record's revision, which the read returned, refuses a write that another node made since the read.
            var value = EncodeSession(record);
            var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
            var written = await records.CompareAndSwapAsync(
                key,
                stored.Revision,
                value,
                lifetime,
                options: null,
                cancellationToken
            );
            return written.IsWritten;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveAsync(
        string storeKey,
        BffSessionMetadata metadata,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var key = SessionKey(storeKey);
            var taken = await records.TakeAsync(key, options: null, cancellationToken);

            if (metadata.SessionId is { Length: > 0 } sessionId)
            {
                var sessionIdIndex = SessionIdIndexKey(metadata.Issuer, sessionId);
                await sets.RemoveAsync(sessionIdIndex, storeKey, options: null, cancellationToken);
            }

            var subjectIndex = SubjectIndexKey(metadata.Issuer, metadata.Subject);
            await sets.RemoveAsync(subjectIndex, storeKey, options: null, cancellationToken);

            var bucket = ClientIndexBucket(storeKey);
            var clientIndex = ClientIndexKey(metadata.Client, bucket);
            await sets.RemoveAsync(clientIndex, storeKey, options: null, cancellationToken);

            return taken is not null;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    private async ValueTask<IReadOnlyList<string>> ListMembersAsync(
        CoordinationKey key,
        CancellationToken cancellationToken
    )
    {
        var members = await sets.ListAsync(key, options: null, cancellationToken);
        return [.. members.Select(member => member.ToString())];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> FindBySessionIdAsync(
        string issuer,
        string sessionId,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var indexKey = SessionIdIndexKey(issuer, sessionId);
            return await ListMembersAsync(indexKey, cancellationToken);
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> FindBySubjectAsync(
        string issuer,
        string subject,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var indexKey = SubjectIndexKey(issuer, subject);
            return await ListMembersAsync(indexKey, cancellationToken);
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<BffSessionClient>> FindClientsAsync(
        IReadOnlyCollection<BffSessionClient> except,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(except);

        try
        {
            var clientsIndex = ClientsIndexKey();
            var members = await ListMembersAsync(clientsIndex, cancellationToken);

            var clients = new List<BffSessionClient>();
            var exceptDigests = except.Select(BffStoreKeys.ClientDigest);
            var resolved = new HashSet<string>(exceptDigests, StringComparer.Ordinal);
            foreach (var member in members)
            {
                if (
                    !BffStoreKeys.TryParseClientMember(member, out var digest)
                    || resolved.Contains(digest)
                )
                    continue;

                var memberValueKey = ClientMemberValueKey(member);
                var stored = await records.ReadAsync(
                    memberValueKey,
                    options: null,
                    cancellationToken
                );
                if (
                    stored is null
                    || BffSessionClientSerializer.Deserialize(stored.Value.Span) is not { } client
                    || BffStoreKeys.ClientDigest(client) != digest
                )
                    continue;

                resolved.Add(digest);
                clients.Add(client);
            }

            return clients;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> FindByClientAsync(
        BffSessionClient client,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var storeKeys = new List<string>();
            for (var bucket = 0L; bucket < ClientIndexBuckets; bucket++)
            {
                var indexKey = ClientIndexKey(client, bucket);
                var members = await ListMembersAsync(indexKey, cancellationToken);
                storeKeys.AddRange(members);
            }

            return storeKeys;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask ForgetEndedSessionAsync(
        BffSessionClient client,
        string storeKey,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var bucket = ClientIndexBucket(storeKey);
            var clientIndex = ClientIndexKey(client, bucket);
            await sets.RemoveAsync(clientIndex, storeKey, options: null, cancellationToken);
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryAddTransactionAsync(
        string transactionKey,
        ReadOnlyMemory<byte> protectedTransaction,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    )
    {
        try
        {
            if (GetTimeToLive(expiresWhen) is not { } timeToLive)
                return false;

            var key = TransactionKey(transactionKey);
            var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
            var created = await records.CreateAsync(
                key,
                protectedTransaction,
                lifetime,
                options: null,
                cancellationToken
            );
            return created.IsWritten;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<ReadOnlyMemory<byte>?> TryTakeTransactionAsync(
        string transactionKey,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var key = TransactionKey(transactionKey);
            var taken = await records.TakeAsync(key, options: null, cancellationToken);
            return taken?.Value;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<BffRefreshLease?> TryAcquireRefreshLeaseAsync(
        string leaseKey,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var key = BffStoreKeys.Lease(leaseKey);
            var owner = BffKeyDerivation.CreateSecret();
            using var lease = RentOwnerBytes(owner, out var value);
            var added = await values.TryAddAsync(key, value, expiresWhen, cancellationToken);
            return added ? new BffRefreshLease(leaseKey, owner) : null;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> IsRefreshLeaseHeldAsync(
        string leaseKey,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var key = BffStoreKeys.Lease(leaseKey);
            var stored = await values.GetAsync(key, cancellationToken);
            return stored is not null;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <inheritdoc />
    public async ValueTask ReleaseRefreshLeaseAsync(
        BffRefreshLease lease,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var key = BffStoreKeys.Lease(lease.LeaseKey);
            using var ownerLease = RentOwnerBytes(lease.Owner, out var owner);
            await values.TryRemoveAsync(key, owner, cancellationToken);
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }
}
