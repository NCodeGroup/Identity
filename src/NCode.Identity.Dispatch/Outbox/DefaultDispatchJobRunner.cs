// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Provides the default implementation of <see cref="IDispatchJobRunner"/>, which runs the handlers of a job in a new
/// dependency injection scope, under the scope of the job's owner.
/// </summary>
// See ADR-1558.
internal sealed class DefaultDispatchJobRunner(
    IServiceScopeFactory serviceScopeFactory,
    IDispatchJobOwnerContext ownerContext,
    ILogger<DefaultDispatchJobRunner> logger
) : IDispatchJobRunner
{
    /// <summary>
    /// Gets the factory of the scopes that handlers resolve in.
    /// </summary>
    private IServiceScopeFactory ServiceScopeFactory { get; } = serviceScopeFactory;

    /// <summary>
    /// Gets the context that begins the scope of a job's owner.
    /// </summary>
    private IDispatchJobOwnerContext OwnerContext { get; } = ownerContext;

    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger<DefaultDispatchJobRunner> Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask RunAsync(
        DispatchJobKind kind,
        IDispatchJob job,
        DispatchContext context,
        string? tenantId,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(job);

        await using var scope = ServiceScopeFactory.CreateAsyncScope();
        using var ownerScope = OwnerContext.BeginScope(tenantId);

        var failure = await DispatchJobHandlers.RunAsync(
            scope.ServiceProvider,
            kind,
            job,
            context,
            Logger,
            cancellationToken
        );

        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }
}
