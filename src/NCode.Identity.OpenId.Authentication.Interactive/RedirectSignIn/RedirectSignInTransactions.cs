// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.Coordination;

namespace NCode.Identity.OpenId.Authentication.Interactive.RedirectSignIn;

/// <summary>
/// Keeps the transaction of a redirect sign-in in the coordination store between the browser's redirect to the upstream
/// provider and its return to the connection's callback. The record is keyed by a value derived from the request's
/// <c>state</c> and holds the transaction encrypted under a key derived from the browser's secret and the <c>state</c>,
/// so the record is of no use without the browser's cookie. It is taken exactly once, before it is decrypted, so a
/// wrong browser secret spends it and cannot probe it again.
/// </summary>
/// <param name="recordService">The service that keeps the records.</param>
/// <param name="hostOptions">The host's coordination options, which name the cluster and the keyspace.</param>
/// <param name="timeProvider">The clock the records expire by.</param>
internal class RedirectSignInTransactions(
    IRecordService recordService,
    IOptions<CoordinationHostOptions> hostOptions,
    TimeProvider timeProvider
)
{
    /// <summary>
    /// The purpose of the key of a transaction's record.
    /// </summary>
    internal const string KeyPurpose = "redirect-sign-in";

    /// <summary>
    /// The number of random bytes of a state and of a browser secret.
    /// </summary>
    private const int RandomByteCount = 32;

    /// <summary>
    /// The largest length of a state or a browser secret that a callback may present.
    /// </summary>
    private const int MaxPresentedLength = 128;

    /// <summary>
    /// The size in bytes of the key derived from the state and of the AES-GCM content key.
    /// </summary>
    private const int KeySize = 32;

    /// <summary>
    /// The size in bytes of the AES-GCM nonce.
    /// </summary>
    private const int NonceSize = 12;

    /// <summary>
    /// The size in bytes of the AES-GCM tag.
    /// </summary>
    private const int TagSize = 16;

    /// <summary>
    /// Gets the HKDF info that derives the transaction record's key from the state.
    /// </summary>
    private static ReadOnlySpan<byte> RecordKeyInfo =>
        "NCode.Identity.Interactive.RedirectSignIn.Key"u8;

    /// <summary>
    /// Gets the HKDF info that derives the key that seals the transaction.
    /// </summary>
    private static ReadOnlySpan<byte> ContentKeyInfo =>
        "NCode.Identity.Interactive.RedirectSignIn.Content"u8;

    private IRecordService RecordService { get; } = recordService;
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Creates the <c>state</c> of a redirect sign-in.
    /// </summary>
    /// <returns>32 random bytes as 43 base64url characters.</returns>
    public static string CreateState() =>
        BinaryTextEncoding.CreateRandomString(RandomByteCount, BinaryTextFormat.Base64UrlStrict);

    /// <summary>
    /// Creates the secret that binds a transaction to the browser that began it.
    /// </summary>
    /// <returns>32 random bytes as 43 base64url characters.</returns>
    public static string CreateBrowserSecret() =>
        BinaryTextEncoding.CreateRandomString(RandomByteCount, BinaryTextFormat.Base64UrlStrict);

    /// <summary>
    /// Derives the key of a transaction's record from its state.
    /// </summary>
    /// <param name="state">The state of the redirect sign-in.</param>
    /// <returns>The base64url record key.</returns>
    private static string DeriveRecordKey(string state)
    {
        using var stateLease = SecureEncoding.UTF8.RentBytes(
            state,
            isSensitive: false,
            out Span<byte> stateBytes
        );

        Span<byte> key = stackalloc byte[KeySize];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, stateBytes, key, salt: [], info: RecordKeyInfo);
        return BinaryTextEncoding.EncodeToString(key, BinaryTextFormat.Base64UrlStrict);
    }

    /// <summary>
    /// Derives the key that encrypts a transaction from the browser's secret and the state.
    /// </summary>
    /// <param name="browserSecret">The secret the browser's cookie carries, which is the key material.</param>
    /// <param name="state">The <c>state</c> of the redirect sign-in, which salts the derivation.</param>
    /// <param name="destination">The span that the derived key is written to.</param>
    private static void DeriveContentKey(string browserSecret, string state, Span<byte> destination)
    {
        using var secretLease = SecureEncoding.UTF8.RentBytes(
            browserSecret,
            isSensitive: true,
            out Span<byte> secretBytes
        );
        using var stateLease = SecureEncoding.UTF8.RentBytes(
            state,
            isSensitive: false,
            out Span<byte> stateBytes
        );

        HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            secretBytes,
            destination,
            salt: stateBytes,
            info: ContentKeyInfo
        );
    }

    /// <summary>
    /// Encrypts a transaction into pooled memory as the nonce, the ciphertext and the tag.
    /// </summary>
    /// <param name="recordKey">The key of the transaction's record, which is bound as associated data.</param>
    /// <param name="state">The <c>state</c> of the redirect sign-in.</param>
    /// <param name="browserSecret">The secret the browser's cookie carries.</param>
    /// <param name="transaction">The transaction to encrypt.</param>
    /// <param name="protectedTransaction">The encrypted transaction, valid until the returned lease is
    /// disposed.</param>
    /// <returns>
    /// The lease of the pooled buffer that holds <paramref name="protectedTransaction"/>, which the caller disposes
    /// once it has stored the value, to clear and return the buffer.
    /// </returns>
    private static IDisposable Protect(
        string recordKey,
        string state,
        string browserSecret,
        RedirectSignInTransaction transaction,
        out ReadOnlyMemory<byte> protectedTransaction
    )
    {
        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            JsonSerializer.Serialize(
                writer,
                transaction,
                RedirectSignInJsonContext.Default.RedirectSignInTransaction
            );
            writer.Flush();
        }

        Span<byte> contentKey = stackalloc byte[KeySize];
        using var contentKeyLifetime = contentKey.GetSecureLifetime();
        DeriveContentKey(browserSecret, state, contentKey);

        using var associatedLease = SecureEncoding.UTF8.RentBytes(
            recordKey,
            isSensitive: false,
            out Span<byte> associatedData
        );

        var plaintext = buffer.WrittenSpan;
        var rental = BufferFactory.Rent(
            NonceSize + plaintext.Length + TagSize,
            isSensitive: false,
            out Memory<byte> memory
        );

        try
        {
            var span = memory.Span;
            var nonce = span[..NonceSize];
            var ciphertext = span.Slice(NonceSize, plaintext.Length);
            var tag = span.Slice(NonceSize + plaintext.Length, TagSize);

            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(contentKey, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
        }
        catch
        {
            rental.Dispose();
            throw;
        }

        protectedTransaction = memory;
        return rental;
    }

    /// <summary>
    /// Decrypts a transaction, returning <see langword="null"/> when it does not authenticate or is malformed.
    /// </summary>
    /// <param name="recordKey">The key of the transaction's record, which is bound as associated data.</param>
    /// <param name="state">The <c>state</c> the callback returned.</param>
    /// <param name="browserSecret">The secret the browser's cookie carried.</param>
    /// <param name="protectedTransaction">The nonce, the ciphertext and the tag.</param>
    /// <returns>The transaction, or <see langword="null"/> when it does not authenticate or is malformed.</returns>
    private static RedirectSignInTransaction? Unprotect(
        string recordKey,
        string state,
        string browserSecret,
        ReadOnlySpan<byte> protectedTransaction
    )
    {
        if (protectedTransaction.Length < NonceSize + TagSize)
        {
            return null;
        }

        var ciphertextLength = protectedTransaction.Length - NonceSize - TagSize;
        var nonce = protectedTransaction[..NonceSize];
        var ciphertext = protectedTransaction.Slice(NonceSize, ciphertextLength);
        var tag = protectedTransaction.Slice(NonceSize + ciphertextLength, TagSize);

        Span<byte> contentKey = stackalloc byte[KeySize];
        using var contentKeyLifetime = contentKey.GetSecureLifetime();
        DeriveContentKey(browserSecret, state, contentKey);

        using var associatedLease = SecureEncoding.UTF8.RentBytes(
            recordKey,
            isSensitive: false,
            out Span<byte> associatedData
        );

        using var plaintextLease = BufferFactory.Rent(
            ciphertextLength,
            isSensitive: true,
            out Span<byte> plaintextBuffer
        );
        var plaintext = plaintextBuffer[..ciphertextLength];

        try
        {
            using var aes = new AesGcm(contentKey, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
        }
        catch (CryptographicException)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(
                plaintext,
                RedirectSignInJsonContext.Default.RedirectSignInTransaction
            );
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Stores a transaction, only while no record exists under the state.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant the sign-in belongs to.</param>
    /// <param name="state">The <c>state</c> of the redirect sign-in.</param>
    /// <param name="browserSecret">The secret the browser's cookie carries.</param>
    /// <param name="transaction">The transaction to store.</param>
    /// <param name="expiresWhen">The instant after which the transaction is gone.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <exception cref="InvalidOperationException">A transaction already exists for the state.</exception>
    public virtual async ValueTask StoreAsync(
        string tenantId,
        string state,
        string browserSecret,
        RedirectSignInTransaction transaction,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);
        ArgumentException.ThrowIfNullOrEmpty(state);
        ArgumentException.ThrowIfNullOrEmpty(browserSecret);
        ArgumentNullException.ThrowIfNull(transaction);

        var recordKey = DeriveRecordKey(state);
        var keyspace = CoordinationKeyspaces.ForTenant(HostOptions.Value, tenantId);
        var key = CoordinationKeys.Create(keyspace, KeyPurpose, recordKey);

        using var lease = Protect(
            recordKey,
            state,
            browserSecret,
            transaction,
            out var protectedTransaction
        );

        var now = TimeProvider.GetUtcNow();
        var timeToLive = new TimeToLive(expiresWhen - now);
        var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
        var created = await RecordService.CreateAsync(
            key,
            protectedTransaction,
            lifetime,
            options: null,
            cancellationToken
        );
        if (!created.IsWritten)
        {
            throw new InvalidOperationException(
                "A redirect sign-in transaction already exists for the state."
            );
        }
    }

    /// <summary>
    /// Takes a transaction, so that no node can take it again.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant the sign-in belongs to.</param>
    /// <param name="state">The <c>state</c> the callback returned.</param>
    /// <param name="browserSecret">The secret the browser's cookie carried.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The transaction, or <see langword="null"/> when there is no record, when the content does not
    /// authenticate under the browser's secret or when it does not deserialize.</returns>
    public virtual async ValueTask<RedirectSignInTransaction?> TakeAsync(
        string tenantId,
        string state,
        string browserSecret,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        if (
            string.IsNullOrEmpty(state)
            || state.Length > MaxPresentedLength
            || string.IsNullOrEmpty(browserSecret)
            || browserSecret.Length > MaxPresentedLength
        )
        {
            return null;
        }

        var recordKey = DeriveRecordKey(state);
        var keyspace = CoordinationKeyspaces.ForTenant(HostOptions.Value, tenantId);
        var key = CoordinationKeys.Create(keyspace, KeyPurpose, recordKey);

        // The record is taken before it is decrypted, so a wrong browser secret spends it.
        var taken = await RecordService.TakeAsync(key, options: null, cancellationToken);
        if (taken is not { } record)
        {
            return null;
        }

        return Unprotect(recordKey, state, browserSecret, record.Value.Span);
    }
}
