// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;

namespace NCode.Identity.Bff.Sessions;

/// <summary>
/// The default <see cref="IBffSessionStore"/>, which keeps sessions, their index entries and login transactions in
/// NCode.Coordination records, under the host's keyspace and the segment <c>bff</c>. One transaction writes a session's
/// record with its index entries and another removes them together, so a stored session always has its entries, and an
/// index lists its entries page by page with no bound on their number. The refresh of a session's tokens is leased by
/// <c>BffRefreshLeases</c> in NCode.Coordination, not by this store; the store keeps only the leases that session
/// retirement takes, each a record whose value is its owner token and which only that owner deletes.
/// </summary>
// See ADR-1290.
internal class DefaultBffSessionStore(
    IRecordService records,
    ITransactionService transactions,
    IOptions<CoordinationHostOptions> hostOptions,
    TimeProvider timeProvider
) : IBffSessionStore
{
    /// <summary>
    /// Gets the keyspace of the BFF under the host's cluster and keyspace segments.
    /// </summary>
    private Keyspace Keyspace { get; } = CreateKeyspace(hostOptions.Value);

    /// <summary>
    /// Creates the keyspace of the BFF: the host's keyspace segments followed by <c>bff</c>.
    /// </summary>
    /// <param name="options">The host's coordination options.</param>
    /// <returns>The keyspace.</returns>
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
    /// <param name="expiresWhen">The instant at which the stored item expires.</param>
    /// <returns>The time to live; or <see langword="null"/> when <paramref name="expiresWhen"/> has passed.</returns>
    private TimeToLive? GetTimeToLive(DateTimeOffset expiresWhen)
    {
        var now = timeProvider.GetUtcNow();
        return TimeToLive.TryCreateUntil(expiresWhen, now, TimeSpan.Zero, out var timeToLive)
            ? timeToLive
            : null;
    }

    /// <summary>
    /// Gets the key of the record of a session.
    /// </summary>
    /// <param name="storeKey">The key of the session.</param>
    /// <returns>The key.</returns>
    private CoordinationKey SessionKey(string storeKey)
    {
        var segment = BffStoreKeys.Session(storeKey);
        return Keyspace.CreateKey(segment);
    }

    /// <summary>
    /// Gets the key of the record of a login transaction.
    /// </summary>
    /// <param name="transactionKey">The key of the login transaction.</param>
    /// <returns>The key.</returns>
    private CoordinationKey TransactionKey(string transactionKey)
    {
        var segment = BffStoreKeys.Transaction(transactionKey);
        return Keyspace.CreateKey(segment);
    }

    /// <summary>
    /// Gets the key under which the entries of the index of an issuer's session id lie.
    /// </summary>
    /// <param name="issuer">The issuer.</param>
    /// <param name="sessionId">The session id.</param>
    /// <returns>The key.</returns>
    private CoordinationKey SessionIdIndexKey(string issuer, string sessionId)
    {
        var segment = BffStoreKeys.SessionIdIndex(issuer, sessionId);
        return Keyspace.CreateKey(segment);
    }

    /// <summary>
    /// Gets the key under which the entries of the index of an issuer's subject lie.
    /// </summary>
    /// <param name="issuer">The issuer.</param>
    /// <param name="subject">The subject.</param>
    /// <returns>The key.</returns>
    private CoordinationKey SubjectIndexKey(string issuer, string subject)
    {
        var segment = BffStoreKeys.SubjectIndex(issuer, subject);
        return Keyspace.CreateKey(segment);
    }

    /// <summary>
    /// Gets the key under which the entries of the index of a client's sessions lie.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <returns>The key.</returns>
    private CoordinationKey ClientIndexKey(BffSessionClient client)
    {
        var segment = BffStoreKeys.ClientIndex(client);
        return Keyspace.CreateKey(segment);
    }

    /// <summary>
    /// Gets the key of the entry of a session in an index: the index's key followed by the session's key.
    /// </summary>
    /// <param name="indexKey">The key of the index.</param>
    /// <param name="storeKey">The key of the session.</param>
    /// <returns>The key.</returns>
    private static CoordinationKey IndexEntryKey(CoordinationKey indexKey, string storeKey) =>
        new(indexKey.Keyspace, [.. indexKey.Segments, storeKey]);

    /// <summary>
    /// Gets the key of the record of a lease.
    /// </summary>
    /// <param name="leaseKey">The key of the lease.</param>
    /// <returns>The key.</returns>
    private CoordinationKey LeaseKey(string leaseKey)
    {
        var segment = BffStoreKeys.Lease(leaseKey);
        return Keyspace.CreateKey(segment);
    }

    /// <summary>
    /// Gets the key under which the entries of the index of the clients that have sessions lie.
    /// </summary>
    /// <returns>The key.</returns>
    private CoordinationKey ClientsIndexKey() => Keyspace.CreateKey(BffStoreKeys.ClientsIndex);

    /// <summary>
    /// Gets the keys of the index entries of a session: its session id's, when it has one, its subject's and its
    /// client's.
    /// </summary>
    /// <param name="storeKey">The key of the session.</param>
    /// <param name="metadata">The metadata of the session.</param>
    /// <returns>The keys.</returns>
    private List<CoordinationKey> IndexEntryKeys(string storeKey, BffSessionMetadata metadata)
    {
        var keys = new List<CoordinationKey>(3);
        if (metadata.SessionId is { Length: > 0 } sessionId)
        {
            var sessionIdIndex = SessionIdIndexKey(metadata.Issuer, sessionId);
            var sessionIdEntry = IndexEntryKey(sessionIdIndex, storeKey);
            keys.Add(sessionIdEntry);
        }

        var subjectIndex = SubjectIndexKey(metadata.Issuer, metadata.Subject);
        var subjectEntry = IndexEntryKey(subjectIndex, storeKey);
        keys.Add(subjectEntry);

        var clientIndex = ClientIndexKey(metadata.Client);
        var clientEntry = IndexEntryKey(clientIndex, storeKey);
        keys.Add(clientEntry);
        return keys;
    }

    /// <inheritdoc />
    /// <remarks>
    /// One transaction writes the session's record, its index entries and its client's entry in the clients index, only
    /// when the record is absent, so a session is either written with every entry or not at all.
    /// </remarks>
    // See ADR-1290 and ADR-1443.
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

            if (GetTimeToLive(metadata.AbsoluteExpiresAt) is not { } entryTimeToLive)
                return false;

            var client = metadata.Client;
            var memberExpiresAt = BffStoreKeys.ClientMemberExpiresAt(metadata.AbsoluteExpiresAt);
            if (GetTimeToLive(memberExpiresAt) is not { } memberTimeToLive)
                return false;

            var key = SessionKey(storeKey);
            var value = EncodeSession(record);
            var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
            var recordWrite = RecordWrite.Put(key, value, lifetime);
            var entryKeys = IndexEntryKeys(storeKey, metadata);
            var writes = new List<RecordWrite>(entryKeys.Count + 2) { recordWrite };

            var entryLifetime = RecordLifetime.ForTimeToLive(entryTimeToLive);
            foreach (var entryKey in entryKeys)
            {
                var entryWrite = RecordWrite.Put(
                    entryKey,
                    ReadOnlyMemory<byte>.Empty,
                    entryLifetime
                );
                writes.Add(entryWrite);
            }

            // A present entry holds the same client and expires at the same instant, so writing it again changes
            // neither.
            using var clientLease = BffSessionClientSerializer.Serialize(
                client,
                out var clientValue
            );
            var member = BffStoreKeys.ClientMember(client, metadata.AbsoluteExpiresAt);
            var clientsIndex = ClientsIndexKey();
            var memberKey = IndexEntryKey(clientsIndex, member);
            var memberLifetime = RecordLifetime.ForTimeToLive(memberTimeToLive);
            var memberWrite = RecordWrite.Put(memberKey, clientValue, memberLifetime);
            writes.Add(memberWrite);

            var absent = RecordCondition.Absent(key);
            var transaction = new RecordTransaction([absent], writes);
            var result = await transactions.ExecuteAsync(
                transaction,
                options: null,
                cancellationToken
            );
            return result.Succeeded;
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
    /// <remarks>
    /// One transaction deletes the session's record and its index entries, and its outcome says whether the record was
    /// there, so when two callers remove one session at once, only one of them is told that it removed it.
    /// </remarks>
    // See ADR-1443.
    public async ValueTask<bool> RemoveAsync(
        string storeKey,
        BffSessionMetadata metadata,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var key = SessionKey(storeKey);
            var entryKeys = IndexEntryKeys(storeKey, metadata);
            var entryDeletes = new List<RecordWrite>(entryKeys.Count);
            foreach (var entryKey in entryKeys)
            {
                var entryDelete = RecordWrite.Delete(entryKey);
                entryDeletes.Add(entryDelete);
            }

            var recordDelete = RecordWrite.Delete(key);
            var absent = RecordCondition.Absent(key);
            var transaction = new RecordTransaction([absent], entryDeletes)
            {
                OnFailure = [recordDelete, .. entryDeletes],
            };
            var result = await transactions.ExecuteAsync(
                transaction,
                options: null,
                cancellationToken
            );
            return result.Status == TransactionStatus.Failed;
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }

    /// <summary>
    /// Lists every entry of an index, reading one page after another until the last, so an index holds any number of
    /// entries.
    /// </summary>
    /// <param name="indexKey">The key of the index.</param>
    /// <param name="cancellationToken">The token to cancel the read.</param>
    /// <returns>The entries, each a record under the index's key.</returns>
    private async ValueTask<List<StoredRecord>> ListEntriesAsync(
        CoordinationKey indexKey,
        CancellationToken cancellationToken
    )
    {
        var entries = new List<StoredRecord>();
        var page = new RecordPageRequest(CoordinationLimits.MaxPageSize);
        while (true)
        {
            var read = await records.ListAsync(indexKey, page, options: null, cancellationToken);
            entries.AddRange(read.Records);
            if (read.ContinuationToken is not { } continuationToken)
                return entries;

            page = new RecordPageRequest(CoordinationLimits.MaxPageSize)
            {
                ContinuationToken = continuationToken,
            };
        }
    }

    /// <summary>
    /// Lists the keys of the sessions an index names: the last segment of each of its entries' keys.
    /// </summary>
    /// <param name="indexKey">The key of the index.</param>
    /// <param name="cancellationToken">The token to cancel the read.</param>
    /// <returns>The keys of the sessions.</returns>
    private async ValueTask<IReadOnlyList<string>> ListStoreKeysAsync(
        CoordinationKey indexKey,
        CancellationToken cancellationToken
    )
    {
        var entries = await ListEntriesAsync(indexKey, cancellationToken);
        var storeKeys = new List<string>(entries.Count);
        foreach (var entry in entries)
        {
            if (!IsEntryOf(indexKey, entry.Key))
                continue;

            var storeKey = entry.Key.Segments[^1].ToString();
            storeKeys.Add(storeKey);
        }

        return storeKeys;
    }

    /// <summary>
    /// Determines whether a listed key is an entry of an index: one segment longer than the index's key.
    /// </summary>
    /// <param name="indexKey">The key of the index.</param>
    /// <param name="key">The listed key.</param>
    /// <returns><see langword="true"/> when the key is an entry of the index.</returns>
    private static bool IsEntryOf(CoordinationKey indexKey, CoordinationKey key) =>
        key.Segments.Length == indexKey.Segments.Length + 1;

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
            return await ListStoreKeysAsync(indexKey, cancellationToken);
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
            return await ListStoreKeysAsync(indexKey, cancellationToken);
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
            var entries = await ListEntriesAsync(clientsIndex, cancellationToken);

            var clients = new List<BffSessionClient>();
            var exceptDigests = except.Select(BffStoreKeys.ClientDigest);
            var resolved = new HashSet<string>(exceptDigests, StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (!IsEntryOf(clientsIndex, entry.Key))
                    continue;

                var member = entry.Key.Segments[^1].ToString();
                if (
                    !BffStoreKeys.TryParseClientMember(member, out var digest)
                    || resolved.Contains(digest)
                    || BffSessionClientSerializer.Deserialize(entry.Value.Span) is not { } client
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
            var indexKey = ClientIndexKey(client);
            return await ListStoreKeysAsync(indexKey, cancellationToken);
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
            var clientIndex = ClientIndexKey(client);
            var entryKey = IndexEntryKey(clientIndex, storeKey);
            // The take deletes the entry, and an entry that is already gone is fine.
            _ = await records.TakeAsync(entryKey, options: null, cancellationToken);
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
            if (GetTimeToLive(expiresWhen) is not { } timeToLive)
                return null;

            var key = LeaseKey(leaseKey);
            var owner = BffKeyDerivation.CreateSecret();
            using var lease = RentOwnerBytes(owner, out var value);
            var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
            var created = await records.CreateAsync(
                key,
                value,
                lifetime,
                options: null,
                cancellationToken
            );
            return created.IsWritten ? new BffRefreshLease(leaseKey, owner) : null;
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
            var key = LeaseKey(leaseKey);
            var stored = await records.ReadAsync(key, options: null, cancellationToken);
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
            var key = LeaseKey(lease.LeaseKey);
            var stored = await records.ReadAsync(key, options: null, cancellationToken);
            if (stored is null)
                return;

            using var ownerLease = RentOwnerBytes(lease.Owner, out var owner);
            if (!CryptographicOperations.FixedTimeEquals(stored.Value.Span, owner.Span))
                return;

            // The revision the read returned refuses the delete when the lease expired since the read and another owner
            // took it again.
            await records.CompareAndDeleteAsync(
                key,
                stored.Revision,
                options: null,
                cancellationToken
            );
        }
        catch (Exception exception) when (IsStoreFailure(exception, cancellationToken))
        {
            throw Unavailable(exception);
        }
    }
}
