// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Accounts.Authentication.Logging;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Accounts.Authentication.Enrollments;

/// <summary>
/// Provides the default <see cref="IPendingEnrollments"/>. It keeps each enrollment in an <see cref="IRecordService"/>
/// record of the tenant's keyspace for ten minutes, so any node of the cell can confirm an enrollment another node
/// began and one caller confirms it. The secret inside the record is an envelope under the tenant's master key. A
/// coordination call that throws propagates the exception, so an enrollment fails closed, and a record that can't be
/// read is logged and ends the enrollment.
/// </summary>
// See ADR-1566.
internal sealed class DefaultPendingEnrollments(
    IRecordService recordService,
    IOptions<CoordinationHostOptions> hostOptions,
    ISecretProtectorProvider secretProtectorProvider,
    ICryptoService cryptoService,
    TimeProvider timeProvider,
    ILogger<DefaultPendingEnrollments> logger
) : IPendingEnrollments
{
    /// <summary>
    /// The number of responses after which an enrollment ends.
    /// </summary>
    internal const int MaxAttempts = 5;

    /// <summary>
    /// The purpose of the key of an enrollment's record.
    /// </summary>
    internal const string KeyPurpose = "second-factor-enrollment";

    /// <summary>
    /// Gets how long an enrollment waits for its confirmation.
    /// </summary>
    internal static TimeSpan Lifetime { get; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Gets the service that stores the enrollments.
    /// </summary>
    private IRecordService RecordService { get; } = recordService;

    /// <summary>
    /// Gets the options that name the cluster in every coordination key.
    /// </summary>
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;

    /// <summary>
    /// Gets the provider of the protector that seals an enrollment's secret under the tenant's master key.
    /// </summary>
    private ISecretProtectorProvider SecretProtectorProvider { get; } = secretProtectorProvider;

    /// <summary>
    /// Gets the service that generates the handle of an enrollment.
    /// </summary>
    private ICryptoService CryptoService { get; } = cryptoService;

    /// <summary>
    /// Gets the clock that dates an enrollment and its end.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger of the records that can't be read.
    /// </summary>
    private ILogger<DefaultPendingEnrollments> Logger { get; } = logger;

    /// <summary>
    /// Creates the key an enrollment is stored under, which names its owner and its handle in the tenant's keyspace.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> whose tenant holds the enrollment.</param>
    /// <param name="owner">Who the enrollment belongs to.</param>
    /// <param name="enrollmentId">The handle of the enrollment.</param>
    /// <returns>The key of the enrollment.</returns>
    private CoordinationKey CreateKey(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        string enrollmentId
    )
    {
        var keyspace = CoordinationKeyspaces.ForTenant(
            HostOptions.Value,
            openIdContext.Tenant.TenantId
        );
        return CoordinationKeys.Create(
            keyspace,
            KeyPurpose,
            owner.Kind,
            owner.LocalAccountId,
            owner.BindingId,
            enrollmentId
        );
    }

    /// <summary>
    /// Creates the context that binds the envelope of an enrollment's secret to its account, kind and handle, so an
    /// envelope moved to another record does not unprotect.
    /// </summary>
    /// <param name="owner">Who the enrollment belongs to.</param>
    /// <param name="enrollmentId">The handle of the enrollment.</param>
    /// <returns>The <see cref="SecretProtectionContext"/> of the secret.</returns>
    private static SecretProtectionContext CreateProtectionContext(
        PendingEnrollmentOwner owner,
        string enrollmentId
    ) =>
        SecretProtectionContext.ForAccountCredential(
            owner.LocalAccountId,
            owner.Kind,
            enrollmentId
        );

    /// <summary>
    /// Writes the state of an enrollment as JSON into a buffer.
    /// </summary>
    /// <param name="state">The state to write.</param>
    /// <param name="destination">The buffer that receives the JSON.</param>
    // The record ends within ten minutes, so none is ever migrated, and it is plain JSON instead of the versioned
    // envelope of a payload stored at rest. See ADR-1566.
    private static void WriteState(PendingEnrollmentState state, IBufferWriter<byte> destination)
    {
        using var writer = new Utf8JsonWriter(destination);
        JsonSerializer.Serialize(
            writer,
            state,
            PendingEnrollmentJsonContext.Default.PendingEnrollmentState
        );
    }

    /// <summary>
    /// Reads the record of an enrollment that has not expired.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> whose tenant holds the enrollment.</param>
    /// <param name="owner">Who the enrollment belongs to.</param>
    /// <param name="key">The key of the enrollment.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The state, its revision and the time it still has, or <see langword="null"/> when there is no such
    /// enrollment or its record is malformed.</returns>
    private async ValueTask<(
        PendingEnrollmentState State,
        Revision Revision,
        TimeToLive TimeToLive
    )?> ReadOrDefaultAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        CoordinationKey key,
        CancellationToken cancellationToken
    )
    {
        var stored = await RecordService.ReadAsync(key, options: null, cancellationToken);
        if (stored is not { } value)
        {
            return null;
        }

        // A malformed record holds no secret to confirm, so the enrollment has ended, the log says why and the end user
        // begins another.
        PendingEnrollmentState? state;
        try
        {
            state = JsonSerializer.Deserialize(
                value.Value.Span,
                PendingEnrollmentJsonContext.Default.PendingEnrollmentState
            );
        }
        catch (JsonException exception)
        {
            var tenantId = openIdContext.Tenant.TenantId;
            Logger.PendingEnrollmentNotRead(exception, tenantId, owner.LocalAccountId);
            return null;
        }

        if (state is null)
        {
            var tenantId = openIdContext.Tenant.TenantId;
            Logger.PendingEnrollmentNotRead(exception: null, tenantId, owner.LocalAccountId);
            return null;
        }

        // An enrollment whose expiry has passed by this node's clock is gone, whatever the provider still holds.
        var now = TimeProvider.GetUtcNow();
        if (!TimeToLive.TryCreateUntil(state.ExpiresWhen, now, TimeSpan.Zero, out var timeToLive))
        {
            return null;
        }

        return (state, value.Revision, timeToLive);
    }

    /// <inheritdoc />
    public async ValueTask<string> CreateAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken
    )
    {
        var enrollmentId = CryptoService.GenerateUrlSafeKey();

        var secretOwner = SecretOwner.ForTenant(openIdContext.Tenant.TenantId);
        var protector = await SecretProtectorProvider.GetProtectorAsync(
            secretOwner,
            [],
            cancellationToken
        );
        var protectionContext = CreateProtectionContext(owner, enrollmentId);
        var protectedSecret = protector.ProtectToString(secret.Span, protectionContext);

        var expiresWhen = TimeProvider.GetUtcNow() + Lifetime;
        var state = new PendingEnrollmentState(protectedSecret, Attempts: 0, expiresWhen);
        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        WriteState(state, buffer);

        var key = CreateKey(openIdContext, owner, enrollmentId);
        var timeToLive = new TimeToLive(Lifetime);
        var recordLifetime = RecordLifetime.ForTimeToLive(timeToLive);
        var created = await RecordService.CreateAsync(
            key,
            buffer.WrittenMemory,
            recordLifetime,
            options: null,
            cancellationToken
        );
        if (!created.IsWritten)
        {
            throw new InvalidOperationException("An enrollment with the same handle exists.");
        }

        return enrollmentId;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRevealAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        string enrollmentId,
        IBufferWriter<byte> destination,
        CancellationToken cancellationToken
    )
    {
        var key = CreateKey(openIdContext, owner, enrollmentId);
        var stored = await ReadOrDefaultAsync(openIdContext, owner, key, cancellationToken);
        if (stored is not { State: var state })
        {
            return false;
        }

        try
        {
            var secretOwner = SecretOwner.ForTenant(openIdContext.Tenant.TenantId);
            var protector = await SecretProtectorProvider.GetProtectorAsync(
                secretOwner,
                [state.ProtectedSecret],
                cancellationToken
            );
            var protectionContext = CreateProtectionContext(owner, enrollmentId);
            protector.Unprotect(state.ProtectedSecret, protectionContext, ref destination);
            return true;
        }
        catch (CryptographicException exception)
        {
            // The master key that protects the secret is gone, or the record was altered, so the enrollment has ended,
            // the log says why and the end user begins another.
            var tenantId = openIdContext.Tenant.TenantId;
            Logger.PendingEnrollmentNotRead(exception, tenantId, owner.LocalAccountId);
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask<int?> CountAttemptAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        string enrollmentId,
        CancellationToken cancellationToken
    )
    {
        var key = CreateKey(openIdContext, owner, enrollmentId);

        // The count is a member of the record, not a counter of its own, so it ends with the enrollment, and a guess at
        // an enrollment that has ended or never began counts nowhere. The swap names the revision that was read, so no
        // response goes uncounted. See ADR-1566.
        //
        // Only a written swap counts a response. A swap is lost when another response was counted or the enrollment
        // ended in between, and the record is then read again. When every round is lost, the other responses have used
        // up the attempts, so the result is null and the caller refuses this response.
        for (var round = 1; round <= MaxAttempts; round++)
        {
            var stored = await ReadOrDefaultAsync(openIdContext, owner, key, cancellationToken);
            if (
                stored
                    is not { State: var state, Revision: var revision, TimeToLive: var timeToLive }
                || state.Attempts >= MaxAttempts
            )
            {
                return null;
            }

            var attempts = state.Attempts + 1;
            var counted = state with { Attempts = attempts };
            using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
            WriteState(counted, buffer);
            var recordLifetime = RecordLifetime.ForTimeToLive(timeToLive);
            var swapped = await RecordService.CompareAndSwapAsync(
                key,
                revision,
                buffer.WrittenMemory,
                recordLifetime,
                options: null,
                cancellationToken
            );
            if (swapped.IsWritten)
            {
                return MaxAttempts - attempts;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TakeAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        string enrollmentId,
        CancellationToken cancellationToken
    )
    {
        var key = CreateKey(openIdContext, owner, enrollmentId);
        var taken = await RecordService.TakeAsync(key, options: null, cancellationToken);
        return taken is not null;
    }
}
