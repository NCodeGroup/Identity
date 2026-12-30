// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Protects the payload of a stored job under the master key of its owner, the job's tenant or the platform, with the
/// purpose <c>dispatch-job-payload</c> and the job's id as the item id, so a payload copied to another job, owner or
/// purpose does not unprotect and a reader of the store learns nothing of it.
/// </summary>
// See ADR-1558.
[PublicAPI]
public interface IDispatchPayloadProtector
{
    /// <summary>
    /// Protects the serialized payload of a job.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant that owns the job, or <see langword="null"/> for a job of
    /// the platform.</param>
    /// <param name="jobId">The identifier of the job, which binds the envelope to it.</param>
    /// <param name="payload">The payload, as its kind serializes it.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>A <see cref="ValueTask{TResult}"/> that completes with the protected payload.</returns>
    ValueTask<string> ProtectAsync(
        string? tenantId,
        Guid jobId,
        JsonElement payload,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Unprotects the payload of a job that <see cref="ProtectAsync"/> protected for the same owner and job.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant that owns the job, or <see langword="null"/> for a job of
    /// the platform.</param>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="protectedPayload">The protected payload.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>A <see cref="ValueTask{TResult}"/> that completes with the payload.</returns>
    /// <exception cref="System.Security.Cryptography.CryptographicException">Thrown when the payload does not unprotect
    /// for the owner and the job.</exception>
    ValueTask<JsonElement> UnprotectAsync(
        string? tenantId,
        Guid jobId,
        string protectedPayload,
        CancellationToken cancellationToken
    );
}
