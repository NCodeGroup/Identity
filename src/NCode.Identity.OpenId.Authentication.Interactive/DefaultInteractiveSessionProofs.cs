// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.OpenId.Authentication.Interactive.Logging;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Provides the default <see cref="IInteractiveSessionProofs"/>. It keeps each proof in an <see cref="IRecordService"/>
/// record of the tenant's keyspace that expires with the proof, so any node of the cell reads a proof another node
/// wrote. A coordination call that throws propagates the exception, and a write that loses each of its attempts to
/// other requests throws, so a change that needs a proof fails closed.
/// </summary>
// See ADR-1566.
internal sealed class DefaultInteractiveSessionProofs(
    IRecordService recordService,
    IOptions<CoordinationHostOptions> hostOptions,
    TimeProvider timeProvider,
    ILogger<DefaultInteractiveSessionProofs> logger
) : IInteractiveSessionProofs
{
    /// <summary>
    /// The purpose of the key of a session's proof.
    /// </summary>
    internal const string KeyPurpose = "session-proof";

    /// <summary>
    /// The number of times a proof is written before a write that other requests keep winning fails.
    /// </summary>
    // See ADR-1222.
    internal const int MaxWriteAttempts = 3;

    /// <summary>
    /// Gets how long a proof lasts.
    /// </summary>
    internal static TimeSpan Lifetime { get; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets the service that stores the proofs.
    /// </summary>
    private IRecordService RecordService { get; } = recordService;

    /// <summary>
    /// Gets the options that name the cluster in every coordination key.
    /// </summary>
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;

    /// <summary>
    /// Gets the clock that dates a proof and its end.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger of the records that can't be read.
    /// </summary>
    private ILogger<DefaultInteractiveSessionProofs> Logger { get; } = logger;

    /// <summary>
    /// Runs an attempt to write a proof until it loses to no other request.
    /// </summary>
    /// <param name="attemptAsync">The attempt, which returns whether it is done; one that lost to another request
    /// isn't, so it runs again.</param>
    /// <param name="state">The state to pass to <paramref name="attemptAsync"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    /// <exception cref="InvalidOperationException">Each attempt lost to another request.</exception>
    private static async ValueTask WriteWithRetriesAsync<TState>(
        Func<TState, CancellationToken, ValueTask<bool>> attemptAsync,
        TState state,
        CancellationToken cancellationToken
    )
    {
        for (var attempt = 1; attempt <= MaxWriteAttempts; attempt++)
        {
            var isDone = await attemptAsync(state, cancellationToken);
            if (isDone)
                return;
        }

        throw new InvalidOperationException(
            "Other requests kept changing the session's proof, so it could not be written."
        );
    }

    /// <summary>
    /// Creates the key a session's proof is stored under.
    /// </summary>
    /// <param name="openIdContext">The context whose tenant holds the session.</param>
    /// <param name="sessionId">The identifier of the session.</param>
    /// <returns>The key of the proof.</returns>
    private CoordinationKey CreateKey(OpenIdContext openIdContext, string sessionId)
    {
        var keyspace = CoordinationKeyspaces.ForTenant(
            HostOptions.Value,
            openIdContext.Tenant.TenantId
        );
        return CoordinationKeys.Create(keyspace, KeyPurpose, sessionId);
    }

    /// <summary>
    /// Writes a proof as JSON into a buffer.
    /// </summary>
    /// <param name="proof">The proof to write.</param>
    /// <param name="destination">The buffer that receives the JSON.</param>
    // The record ends within five minutes, so none is ever migrated, and it is plain JSON instead of the versioned
    // envelope of a payload stored at rest. See ADR-1566.
    private static void Write(InteractiveSessionProof proof, IBufferWriter<byte> destination)
    {
        using var writer = new Utf8JsonWriter(destination);
        JsonSerializer.Serialize(
            writer,
            proof,
            InteractiveSessionProofJsonContext.Default.InteractiveSessionProof
        );
    }

    /// <summary>
    /// Reads the record of a proof that hasn't ended.
    /// </summary>
    /// <param name="openIdContext">The context whose tenant holds the session.</param>
    /// <param name="key">The key of the proof.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The proof, its revision and the time it still has, or <see langword="null"/> when there is none or its
    /// record is malformed.</returns>
    private async ValueTask<(
        InteractiveSessionProof Proof,
        Revision Revision,
        TimeToLive TimeToLive
    )?> ReadOrDefaultAsync(
        OpenIdContext openIdContext,
        CoordinationKey key,
        CancellationToken cancellationToken
    )
    {
        var stored = await RecordService.ReadAsync(key, options: null, cancellationToken);
        if (stored is not { } value)
            return null;

        // A malformed record proves nothing, so it reads as no proof, the log says why and the end user confirms
        // themselves again.
        InteractiveSessionProof? proof;
        try
        {
            proof = JsonSerializer.Deserialize(
                value.Value.Span,
                InteractiveSessionProofJsonContext.Default.InteractiveSessionProof
            );
        }
        catch (JsonException exception)
        {
            Logger.SessionProofNotRead(exception, openIdContext.Tenant.TenantId);
            return null;
        }

        if (proof is null)
        {
            Logger.SessionProofNotRead(exception: null, openIdContext.Tenant.TenantId);
            return null;
        }

        var now = TimeProvider.GetUtcNow();
        if (!TimeToLive.TryCreateUntil(proof.ExpiresWhen, now, TimeSpan.Zero, out var timeToLive))
        {
            return null;
        }

        return (proof, value.Revision, timeToLive);
    }

    /// <inheritdoc />
    public async ValueTask StartAsync(
        OpenIdContext openIdContext,
        string sessionId,
        bool hasFactor,
        CancellationToken cancellationToken
    )
    {
        var key = CreateKey(openIdContext, sessionId);
        var expiresWhen = TimeProvider.GetUtcNow() + Lifetime;
        var proof = new InteractiveSessionProof(expiresWhen, hasFactor);
        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        Write(proof, buffer);
        var timeToLive = new TimeToLive(Lifetime);
        var recordLifetime = RecordLifetime.ForTimeToLive(timeToLive);

        await WriteWithRetriesAsync(
            static (state, token) =>
                state.Proofs.TryStartAsync(state.key, state.Value, state.recordLifetime, token),
            (Proofs: this, key, Value: buffer.WrittenMemory, recordLifetime),
            cancellationToken
        );
    }

    /// <summary>
    /// Attempts to write a new proof. A session has one proof, so an attempt that finds another takes it away, and the
    /// next one writes in its place.
    /// </summary>
    /// <param name="key">The key of the proof.</param>
    /// <param name="value">The proof as JSON.</param>
    /// <param name="recordLifetime">How long the record lasts.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when the proof is written.</returns>
    private async ValueTask<bool> TryStartAsync(
        CoordinationKey key,
        ReadOnlyMemory<byte> value,
        RecordLifetime recordLifetime,
        CancellationToken cancellationToken
    )
    {
        var created = await RecordService.CreateAsync(
            key,
            value,
            recordLifetime,
            options: null,
            cancellationToken
        );
        if (created.IsWritten)
            return true;

        await RecordService.TakeAsync(key, options: null, cancellationToken);
        return false;
    }

    /// <inheritdoc />
    public async ValueTask<InteractiveSessionProof?> GetOrDefaultAsync(
        OpenIdContext openIdContext,
        string sessionId,
        CancellationToken cancellationToken
    )
    {
        var key = CreateKey(openIdContext, sessionId);
        var stored = await ReadOrDefaultAsync(openIdContext, key, cancellationToken);
        return stored?.Proof;
    }

    /// <inheritdoc />
    public async ValueTask UpdateAsync(
        OpenIdContext openIdContext,
        string sessionId,
        Func<InteractiveSessionProof, InteractiveSessionProof> update,
        CancellationToken cancellationToken
    )
    {
        var key = CreateKey(openIdContext, sessionId);
        await WriteWithRetriesAsync(
            static (state, token) =>
                state.Proofs.TryUpdateAsync(state.openIdContext, state.key, state.update, token),
            (Proofs: this, openIdContext, key, update),
            cancellationToken
        );
    }

    /// <summary>
    /// Attempts to change the stored proof, which each attempt reads again.
    /// </summary>
    /// <param name="openIdContext">The context whose tenant holds the session.</param>
    /// <param name="key">The key of the proof.</param>
    /// <param name="update">The function that returns the changed proof from the stored one.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when the proof is changed, or there is none to change.</returns>
    private async ValueTask<bool> TryUpdateAsync(
        OpenIdContext openIdContext,
        CoordinationKey key,
        Func<InteractiveSessionProof, InteractiveSessionProof> update,
        CancellationToken cancellationToken
    )
    {
        var stored = await ReadOrDefaultAsync(openIdContext, key, cancellationToken);
        if (stored is not { Proof: var proof, Revision: var revision, TimeToLive: var timeToLive })
            return true;

        var updated = update(proof) with { ExpiresWhen = proof.ExpiresWhen };
        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        Write(updated, buffer);
        var recordLifetime = RecordLifetime.ForTimeToLive(timeToLive);
        var swapped = await RecordService.CompareAndSwapAsync(
            key,
            revision,
            buffer.WrittenMemory,
            recordLifetime,
            options: null,
            cancellationToken
        );
        return swapped.IsWritten;
    }
}
