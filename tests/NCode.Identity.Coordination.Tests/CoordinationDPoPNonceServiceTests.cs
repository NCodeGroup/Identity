// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public sealed class CoordinationDPoPNonceServiceTests : BaseTests, IAsyncLifetime
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static IOptions<CoordinationHostOptions> HostOptions { get; } =
        Options.Create(new CoordinationHostOptions { Cluster = "test" });

    // The provider reads this clock, so a nonce's record expires when the test moves it.
    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider ServiceProvider { get; }

    public CoordinationDPoPNonceServiceTests()
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TimeProvider>(TimeProvider);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );

        ServiceProvider = serviceCollection.BuildServiceProvider();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();

    private CoordinationDPoPNonceService CreateNode()
    {
        var records = ServiceProvider.GetRequiredService<IRecordService>();
        return new CoordinationDPoPNonceService(records, HostOptions);
    }

    #region IssueNonceAsync Tests

    [Fact]
    public async Task IssueNonceAsync_ReturnsADistinct32CharacterNonce()
    {
        var service = CreateNode();

        var first = await service.IssueNonceAsync("tenant-a", CancellationToken.None);
        var second = await service.IssueNonceAsync("tenant-a", CancellationToken.None);

        Assert.Equal(32, first.Length);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task IssueNonceAsync_WhenTheProviderFails_Throws()
    {
        var failure = new InvalidOperationException("provider unavailable");
        var mockRecords = CreateStrictMock<IRecordService>();
        mockRecords
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Throws(failure)
            .Verifiable();
        var service = new CoordinationDPoPNonceService(mockRecords.Object, HostOptions);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.IssueNonceAsync("tenant-a", CancellationToken.None)
        );

        Assert.Same(failure, thrown);
    }

    [Fact]
    public async Task IssueNonceAsync_WithoutPartition_Throws()
    {
        var service = CreateNode();

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await service.IssueNonceAsync(CancellationToken.None)
        );
    }

    #endregion

    #region ValidateNonceAsync Tests

    [Fact]
    public async Task ValidateNonceAsync_NonceOfItsPartition_Passes()
    {
        var service = CreateNode();
        var nonce = await service.IssueNonceAsync("tenant-a", CancellationToken.None);

        var result = await service.ValidateNonceAsync("tenant-a", nonce, CancellationToken.None);

        Assert.True(result.IsValid);
        Assert.Null(result.NextNonce);
    }

    [Fact]
    public async Task ValidateNonceAsync_NonceIssuedByAnotherNode_Passes()
    {
        var issuer = CreateNode();
        var validator = CreateNode();
        var nonce = await issuer.IssueNonceAsync("tenant-a", CancellationToken.None);

        var result = await validator.ValidateNonceAsync("tenant-a", nonce, CancellationToken.None);

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateNonceAsync_NonceOfAnotherPartition_FailsWithANewNonce()
    {
        var service = CreateNode();
        var nonce = await service.IssueNonceAsync("tenant-a", CancellationToken.None);

        var result = await service.ValidateNonceAsync("tenant-b", nonce, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.NotNull(result.NextNonce);
        Assert.NotEqual(nonce, result.NextNonce);
    }

    [Fact]
    public async Task ValidateNonceAsync_FailureNonce_PassesInItsPartition()
    {
        var service = CreateNode();
        var failed = await service.ValidateNonceAsync("tenant-a", null, CancellationToken.None);
        Assert.False(failed.IsValid);

        var result = await service.ValidateNonceAsync(
            "tenant-a",
            failed.NextNonce,
            CancellationToken.None
        );

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenJustBeforeFiveMinutesPassed_Passes()
    {
        var service = CreateNode();
        var almostLifetime = TimeSpan.FromMinutes(5) - TimeSpan.FromTicks(1);
        var nonce = await service.IssueNonceAsync("tenant-a", CancellationToken.None);

        TimeProvider.Advance(almostLifetime);
        var result = await service.ValidateNonceAsync("tenant-a", nonce, CancellationToken.None);

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenFiveMinutesPassed_FailsWithANewNonce()
    {
        var service = CreateNode();
        var lifetime = TimeSpan.FromMinutes(5);
        var nonce = await service.IssueNonceAsync("tenant-a", CancellationToken.None);

        TimeProvider.Advance(lifetime);
        var result = await service.ValidateNonceAsync("tenant-a", nonce, CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.NotNull(result.NextNonce);
        Assert.NotEqual(nonce, result.NextNonce);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenTheProviderFails_Throws()
    {
        var failure = new InvalidOperationException("provider unavailable");
        var mockRecords = CreateStrictMock<IRecordService>();
        mockRecords
            .Setup(x =>
                x.ReadAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Throws(failure)
            .Verifiable();
        var service = new CoordinationDPoPNonceService(mockRecords.Object, HostOptions);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.ValidateNonceAsync("tenant-a", "nonce-1", CancellationToken.None)
        );

        Assert.Same(failure, thrown);
    }

    [Fact]
    public async Task ValidateNonceAsync_WithoutPartition_Throws()
    {
        var service = CreateNode();

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await service.ValidateNonceAsync("nonce", CancellationToken.None)
        );
    }

    #endregion
}
