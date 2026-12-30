// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides the invocation of a job's handler under its owner.
/// </summary>
// See ADR-1558.
[PublicAPI]
public interface IDispatchJobRunner
{
    /// <summary>
    /// Determines whether this runner runs the jobs of a kind, so a drainer claims only those and leaves the others for
    /// a node that runs them.
    /// </summary>
    /// <param name="kind">The registered <see cref="DispatchJobKind"/>.</param>
    /// <returns><see langword="true"/> if this runner runs the jobs of <paramref name="kind"/>; otherwise,
    /// <see langword="false"/>.</returns>
    bool CanRun(DispatchJobKind kind);

    /// <summary>
    /// Runs the handler of a job, and throws when the job fails.
    /// </summary>
    /// <param name="kind">The registered <see cref="DispatchJobKind"/> of the job.</param>
    /// <param name="job">The job to run.</param>
    /// <param name="context">The <see cref="DispatchContext"/> of the attempt.</param>
    /// <param name="tenantId">The identifier of the tenant that owns the job, or <see langword="null"/> for the
    /// platform.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask RunAsync(
        DispatchJobKind kind,
        IDispatchJob job,
        DispatchContext context,
        string? tenantId,
        CancellationToken cancellationToken
    );
}
