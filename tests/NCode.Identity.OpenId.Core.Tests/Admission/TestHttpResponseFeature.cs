// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http.Features;

namespace NCode.Identity.OpenId.Core.Tests.Admission;

/// <summary>
/// An <see cref="IHttpResponseFeature"/> that keeps the callbacks registered to run once the response completes, so a
/// test completes the response by running them.
/// </summary>
internal sealed class TestHttpResponseFeature : HttpResponseFeature
{
    /// <summary>
    /// Gets the callbacks registered to run once the response completes, with their state, in the order they were
    /// registered.
    /// </summary>
    private List<(Func<object, Task> Callback, object State)> CompletedCallbacks { get; } = [];

    /// <inheritdoc />
    public override void OnCompleted(Func<object, Task> callback, object state) =>
        CompletedCallbacks.Add((callback, state));

    /// <summary>
    /// Completes the response: runs each callback registered to run once it completes, the last registered first.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe between callbacks.</param>
    /// <returns>A <see cref="ValueTask"/> that completes once every callback has run.</returns>
    public async ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        for (var index = CompletedCallbacks.Count - 1; index >= 0; index--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (callback, state) = CompletedCallbacks[index];
            await callback(state);
        }

        CompletedCallbacks.Clear();
    }
}
