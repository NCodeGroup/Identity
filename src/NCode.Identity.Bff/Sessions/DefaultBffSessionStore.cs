// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;

namespace NCode.Identity.Bff.Sessions;

/// <summary>
/// The default <see cref="IBffSessionStore"/>, which keeps sessions and login transactions in NCode.Coordination
/// records and indexes the sessions in its sets, under the host's keyspace and the segment <c>bff</c>. The refresh of a
/// session's tokens is leased by <c>BffRefreshLeases</c> in NCode.Coordination, not by this store; the store keeps only
/// the leases that session retirement takes, each a record whose value is its owner token and which only that owner
/// deletes.
/// </summary>
internal class DefaultBffSessionStore(
    IRecordService records,
    ISetService sets,
    IOptions<CoordinationHostOptions> hostOptions,
    TimeProvider timeProvider
) : IBffSessionStore
{
    /// <summary>
    /// The number of sets that the sessions of one client are spread across, so that no set reaches the provider's
    /// limit on the members of a set.
    /// </summary>
    internal const int ClientIndexBuckets = 64;

    private const string Base64UrlAlphabet =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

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
    /// Gets the key of the set that indexes the sessions of an issuer's session id.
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
    /// Gets the key of the set that indexes the sessions of an issuer's subject.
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
    /// Gets the key of one bucket of the set that indexes the sessions of a client.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <param name="bucket">The bucket, below <see cref="ClientIndexBuckets"/>.</param>
    /// <returns>The key.</returns>
    private CoordinationKey ClientIndexKey(BffSessionClient client, long bucket)
    {
        var segment = BffStoreKeys.ClientIndex(client);
        return Keyspace.CreateKey(segment, bucket);
    }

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
    /// Gets the key of the set that indexes the clients that have sessions.
    /// </summary>
    /// <returns>The key.</returns>
    private CoordinationKey ClientsIndexKey() => Keyspace.CreateKey(BffStoreKeys.ClientsIndex);

    /// <summary>
    /// Gets the key of the record that holds the client of a member of the clients index.
    /// </summary>
    /// <param name="member">The member of the clients index.</param>
    /// <returns>The key.</returns>
    private CoordinationKey ClientMemberValueKey(string member)
    {
        var segment = BffStoreKeys.ClientMemberValue(member);
        return Keyspace.CreateKey(segment);
    }

    /// <summary>
    /// Gets the bucket of a session in its client's index. The first character of a store key, a base64url secret,
    /// spreads the sessions of a client evenly across the buckets by its 6-bit value.
    /// </summary>
    /// <param name="storeKey">The key of the session.</param>
    /// <returns>The bucket, below <see cref="ClientIndexBuckets"/>.</returns>
    private static long ClientIndexBucket(string storeKey)
    {
        var index = Base64UrlAlphabet.IndexOf(storeKey[0]);
        return index >= 0 ? index : storeKey[0] % ClientIndexBuckets;
    }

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

    /// <summary>
    /// Lists the members of a set as strings.
    /// </summary>
    /// <param name="key">The key of the set.</param>
    /// <param name="cancellationToken">The token to cancel the read.</param>
    /// <returns>The members.</returns>
    private async ValueTask<IReadOnlyList<string>> ListMembersAsync(
        CoordinationKey key,
        CancellationToken cancellationToken
    )
    {
        var members = await sets.ListAsync(key, options: null, cancellationToken);
        var list = new List<string>();
        foreach (var member in members)
        {
            var text = member.ToString();
            list.Add(text);
        }

        return list;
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
    /// <remarks>One lookup reads every one of the <see cref="ClientIndexBuckets"/> sets, concurrently.</remarks>
    public async ValueTask<IReadOnlyList<string>> FindByClientAsync(
        BffSessionClient client,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var reads = new Task<IReadOnlyList<string>>[ClientIndexBuckets];
            for (var bucket = 0; bucket < ClientIndexBuckets; bucket++)
            {
                var indexKey = ClientIndexKey(client, bucket);
                reads[bucket] = ListMembersAsync(indexKey, cancellationToken).AsTask();
            }

            var lists = await Task.WhenAll(reads);
            var storeKeys = new List<string>();
            foreach (var members in lists)
                storeKeys.AddRange(members);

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
