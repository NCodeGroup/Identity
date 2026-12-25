// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.Bff.Tests.Coordination;
using NCode.Identity.Bff.Tokens;
using Xunit;

namespace NCode.Identity.Bff.Tests.Tokens;

public class BffRefreshLeasesTests : BaseTests
{
    private static TimeSpan Duration { get; } = TimeSpan.FromSeconds(40);

    private static DateTimeOffset Now { get; } = new(2026, 1, 2, 5, 0, 0, TimeSpan.Zero);

    private static TimeSpan PastTheLease { get; } = TimeSpan.FromSeconds(41);

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider Provider { get; }

    public BffRefreshLeasesTests() =>
        Provider = BffCoordination.CreateServiceProvider(TimeProvider);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Provider.Dispose();

        base.Dispose(disposing);
    }

    // Two instances over one provider act as two nodes that share it.
    private BffRefreshLeases CreateNode(ILeaseService? leases = null)
    {
        var records = Provider.GetRequiredService<IRecordService>();
        var hostOptions = BffCoordination.CreateHostOptions();
        leases ??= Provider.GetRequiredService<ILeaseService>();
        return new BffRefreshLeases(leases, records, hostOptions);
    }

    private static async ValueTask<BffRefreshHold> AcquireAsync(
        BffRefreshLeases node,
        CancellationToken cancellationToken
    )
    {
        var hold = await node.TryAcquireAsync(
            "store-key",
            "refresh-token",
            Duration,
            cancellationToken
        );
        Assert.NotNull(hold);
        return hold;
    }

    private static async ValueTask<bool> TryAcquireAndAdmitAsync(
        BffRefreshLeases node,
        CancellationToken cancellationToken
    )
    {
        await Task.Yield();
        var hold = await node.TryAcquireAsync(
            "store-key",
            "refresh-token",
            Duration,
            cancellationToken
        );
        return hold is not null && await node.TryAdmitAsync(hold, cancellationToken);
    }

    [Fact]
    public async Task TryAdmitAsync_LeasePassedToAnotherThatReachedTheFence_RefusesTheStaleHolder()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var stale = await AcquireAsync(node, CancellationToken.None);
        TimeProvider.Advance(PastTheLease);
        var newer = await AcquireAsync(other, CancellationToken.None);

        var newerAdmitted = await other.TryAdmitAsync(newer, CancellationToken.None);
        var staleAdmitted = await node.TryAdmitAsync(stale, CancellationToken.None);

        Assert.True(newerAdmitted);
        Assert.False(staleAdmitted);
    }

    [Fact]
    public async Task TryAdmitAsync_LeasePassedToAnotherThatHasNotReachedTheFence_RefusesTheStaleHolder()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var stale = await AcquireAsync(node, CancellationToken.None);
        TimeProvider.Advance(PastTheLease);
        var newer = await AcquireAsync(other, CancellationToken.None);

        var staleAdmitted = await node.TryAdmitAsync(stale, CancellationToken.None);
        var newerAdmitted = await other.TryAdmitAsync(newer, CancellationToken.None);

        Assert.False(staleAdmitted);
        Assert.True(newerAdmitted);
    }

    [Fact]
    public async Task ReleaseAsync_LeasePassedToAnother_LeavesTheNewerLease()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var stale = await AcquireAsync(node, CancellationToken.None);
        TimeProvider.Advance(PastTheLease);
        await AcquireAsync(other, CancellationToken.None);

        await node.ReleaseAsync(stale, CancellationToken.None);

        var hold = await node.TryAcquireAsync(
            "store-key",
            "refresh-token",
            Duration,
            CancellationToken.None
        );

        Assert.Null(hold);
    }

    [Fact]
    public async Task TryAdmitAsync_TwoNodesConcurrently_AdmitsOne()
    {
        var (node, other) = (CreateNode(), CreateNode());
        var first = TryAcquireAndAdmitAsync(node, CancellationToken.None).AsTask();
        var second = TryAcquireAndAdmitAsync(other, CancellationToken.None).AsTask();

        var admitted = await Task.WhenAll(first, second);

        Assert.Single(admitted, x => x);
    }

    [Fact]
    public async Task TryAcquireAsync_ProviderFails_ThrowsStoreUnavailable()
    {
        var failure = new CoordinationException(
            CoordinationErrorCodes.Unavailable,
            false,
            "Unavailable."
        );
        var mockLeases = CreateStrictMock<ILeaseService>();
        mockLeases
            .Setup(x =>
                x.TryAcquireAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<LeaseTerms>(),
                    null,
                    CancellationToken.None
                )
            )
            .Returns(() => ValueTask.FromException<LeaseAcquireResult>(failure));
        var node = CreateNode(mockLeases.Object);

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await node.TryAcquireAsync(
                "store-key",
                "refresh-token",
                Duration,
                CancellationToken.None
            )
        );

        Assert.Same(failure, exception.InnerException);
    }
}
