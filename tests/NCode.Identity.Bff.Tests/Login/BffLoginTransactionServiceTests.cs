// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NCode.Coordination;
using NCode.Identity.Bff.Login;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Bff.Tests.Coordination;
using NCode.Identity.Bff.Tests.Diagnostics;
using Xunit;

namespace NCode.Identity.Bff.Tests.Login;

public class BffLoginTransactionServiceTests : IAsyncLifetime
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);

    private ServiceProvider Provider { get; }
    private BffLoginTransactionService Service { get; }

    public BffLoginTransactionServiceTests()
    {
        var timeProvider = new FakeTimeProvider(Now);
        Provider = BffCoordination.CreateServiceProvider(timeProvider);
        Service = CreateService();
    }

    // Each service has a store of its own over the one provider, as a node of the cluster has.
    private BffLoginTransactionService CreateService()
    {
        var store = BffCoordination.CreateStore(Provider);
        var instrumentedStore = BffTestTelemetry.Instrument(store);
        return new BffLoginTransactionService(instrumentedStore);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await Provider.DisposeAsync();

    private static BffLoginTransaction CreateTransaction() =>
        new()
        {
            Issuer = "https://op.example",
            RedirectUri = "https://app.example/bff/callback",
            CodeVerifier = "verifier",
            Nonce = "nonce",
            ReturnUrl = "/home",
            DPoPJwkThumbprint = "jkt",
            MaxAge = 30,
        };

    private static DateTimeOffset ExpiresWhen => Now.AddMinutes(10);

    #region StoreAsync and TakeAsync Tests

    [Fact]
    public async Task TakeAsync_AfterStore_RoundTripsTheTransaction()
    {
        var state = BffKeyDerivation.CreateSecret();
        var initiator = BffKeyDerivation.CreateSecret();
        var transaction = CreateTransaction();
        await Service.StoreAsync(
            state,
            initiator,
            transaction,
            ExpiresWhen,
            CancellationToken.None
        );

        var result = await Service.TakeAsync(state, initiator, CancellationToken.None);

        Assert.Null(result.FailureReason);
        Assert.Equal(transaction, result.Transaction);
    }

    [Fact]
    public async Task TakeAsync_SecondTake_IsUnknownState()
    {
        var state = BffKeyDerivation.CreateSecret();
        var initiator = BffKeyDerivation.CreateSecret();
        await Service.StoreAsync(
            state,
            initiator,
            CreateTransaction(),
            ExpiresWhen,
            CancellationToken.None
        );
        await Service.TakeAsync(state, initiator, CancellationToken.None);

        var result = await Service.TakeAsync(state, initiator, CancellationToken.None);

        Assert.Null(result.Transaction);
        Assert.Equal(BffLoginFailureReasons.UnknownState, result.FailureReason);
    }

    [Fact]
    public async Task TakeAsync_AnotherInitiator_IsInitiatorMismatch()
    {
        var state = BffKeyDerivation.CreateSecret();
        await Service.StoreAsync(
            state,
            BffKeyDerivation.CreateSecret(),
            CreateTransaction(),
            ExpiresWhen,
            CancellationToken.None
        );

        var result = await Service.TakeAsync(
            state,
            BffKeyDerivation.CreateSecret(),
            CancellationToken.None
        );

        Assert.Null(result.Transaction);
        Assert.Equal(BffLoginFailureReasons.InitiatorMismatch, result.FailureReason);
    }

    [Fact]
    public async Task TakeAsync_TamperedTransaction_IsInitiatorMismatch()
    {
        var state = BffKeyDerivation.CreateSecret();
        var initiator = BffKeyDerivation.CreateSecret();
        await Service.StoreAsync(
            state,
            initiator,
            CreateTransaction(),
            ExpiresWhen,
            CancellationToken.None
        );

        Assert.True(
            BffKeyDerivation.TryDeriveIdentifier(
                state,
                BffKeyDerivation.LoginIdPurpose,
                out var key
            )
        );
        var segment = BffStoreKeys.Transaction(key);
        var storeKey = BffCoordination.Keyspace.CreateKey(segment);
        var records = Provider.GetRequiredService<IRecordService>();
        var stored = await records.ReadAsync(storeKey, null, CancellationToken.None);
        Assert.NotNull(stored);
        var tampered = stored.Value.ToArray();
        tampered[^1] ^= 0xFF;
        var tenMinutes = TimeSpan.FromMinutes(10);
        var timeToLive = new TimeToLive(tenMinutes);
        var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
        var replaced = await records.CompareAndSwapAsync(
            storeKey,
            stored.Revision,
            tampered,
            lifetime,
            null,
            CancellationToken.None
        );
        Assert.True(replaced.IsWritten);

        var result = await Service.TakeAsync(state, initiator, CancellationToken.None);

        Assert.Null(result.Transaction);
        Assert.Equal(BffLoginFailureReasons.InitiatorMismatch, result.FailureReason);
    }

    [Fact]
    public async Task TakeAsync_MissingInitiator_IsInitiatorMismatch()
    {
        var state = BffKeyDerivation.CreateSecret();
        await Service.StoreAsync(
            state,
            BffKeyDerivation.CreateSecret(),
            CreateTransaction(),
            ExpiresWhen,
            CancellationToken.None
        );

        var result = await Service.TakeAsync(state, null, CancellationToken.None);

        Assert.Equal(BffLoginFailureReasons.InitiatorMismatch, result.FailureReason);
    }

    [Fact]
    public async Task TakeAsync_BadState_IsUnknownState()
    {
        var result = await Service.TakeAsync(
            "bad",
            BffKeyDerivation.CreateSecret(),
            CancellationToken.None
        );

        Assert.Equal(BffLoginFailureReasons.UnknownState, result.FailureReason);
    }

    [Fact]
    public async Task StoreAsync_ExistingState_Throws()
    {
        var state = BffKeyDerivation.CreateSecret();
        var initiator = BffKeyDerivation.CreateSecret();
        await Service.StoreAsync(
            state,
            initiator,
            CreateTransaction(),
            ExpiresWhen,
            CancellationToken.None
        );

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.StoreAsync(
                state,
                initiator,
                CreateTransaction(),
                ExpiresWhen,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task TakeAsync_OnAnotherNode_RedeemsTheTransactionOnce()
    {
        var state = BffKeyDerivation.CreateSecret();
        var initiator = BffKeyDerivation.CreateSecret();
        var transaction = CreateTransaction();
        await Service.StoreAsync(
            state,
            initiator,
            transaction,
            ExpiresWhen,
            CancellationToken.None
        );
        var otherNode = CreateService();

        var first = await otherNode.TakeAsync(state, initiator, CancellationToken.None);
        var second = await Service.TakeAsync(state, initiator, CancellationToken.None);

        Assert.Equal(transaction, first.Transaction);
        Assert.Equal(BffLoginFailureReasons.UnknownState, second.FailureReason);
    }

    [Fact]
    public async Task TakeAsync_ConcurrentOnTwoNodes_ExactlyOneWins()
    {
        var state = BffKeyDerivation.CreateSecret();
        var initiator = BffKeyDerivation.CreateSecret();
        var transaction = CreateTransaction();
        await Service.StoreAsync(
            state,
            initiator,
            transaction,
            ExpiresWhen,
            CancellationToken.None
        );
        var otherNode = CreateService();

        var gate = new TaskCompletionSource();
        var firstTake = Task.Run(async () =>
        {
            await gate.Task;
            return await Service.TakeAsync(state, initiator, CancellationToken.None);
        });
        var secondTake = Task.Run(async () =>
        {
            await gate.Task;
            return await otherNode.TakeAsync(state, initiator, CancellationToken.None);
        });
        gate.SetResult();
        var results = await Task.WhenAll(firstTake, secondTake);

        Assert.Single(results, x => x.Transaction is not null);
        Assert.Single(results, x => x.FailureReason == BffLoginFailureReasons.UnknownState);
    }

    #endregion
}
