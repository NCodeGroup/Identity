// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

public sealed class LocalAccountCredentialSavesTests
{
    private List<bool> Attempts { get; } = [];

    // Runs an attempt whose first saves lose, and notes for each attempt whether it was told to be the last.
    private ValueTask<string> RunAsync(
        Exception failure,
        int failures,
        CancellationToken cancellationToken
    ) =>
        LocalAccountCredentialSaves.RunAsync(
            (state, isLastAttempt, _) =>
            {
                Attempts.Add(isLastAttempt);
                return Attempts.Count <= failures
                    ? ValueTask.FromException<string>(failure)
                    : ValueTask.FromResult(state);
            },
            "saved",
            cancellationToken
        );

    #region RunAsync Tests

    [Fact]
    public async Task RunAsync_NoSaveLoses_RunsOneAttempt()
    {
        var result = await RunAsync(
            new StoreConcurrencyException(),
            failures: 0,
            CancellationToken.None
        );

        Assert.Equal("saved", result);
        Assert.Equal([false], Attempts);
    }

    [Fact]
    public async Task RunAsync_TwoSavesLose_RunsTheLastAttempt()
    {
        var result = await RunAsync(
            new StoreConcurrencyException(),
            failures: 2,
            CancellationToken.None
        );

        Assert.Equal("saved", result);
        Assert.Equal([false, false, true], Attempts);
    }

    [Fact]
    public async Task RunAsync_EverySaveLoses_ThrowsAfterTheLastAttempt()
    {
        var failure = new StoreConcurrencyException();

        var exception = await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await RunAsync(failure, failures: 3, CancellationToken.None)
        );

        Assert.Same(failure, exception);
        Assert.Equal([false, false, true], Attempts);
    }

    [Fact]
    public async Task RunAsync_AnotherFailure_IsNotTriedAgain()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await RunAsync(new InvalidOperationException(), failures: 1, CancellationToken.None)
        );

        Assert.Single(Attempts);
    }

    #endregion
}
