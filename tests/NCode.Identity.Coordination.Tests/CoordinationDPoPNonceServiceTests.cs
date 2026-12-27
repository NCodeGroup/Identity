// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public sealed class CoordinationDPoPNonceServiceTests : IAsyncLifetime
{
    private ServiceProvider ServiceProvider { get; }

    public CoordinationDPoPNonceServiceTests()
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);

        var serviceCollection = new ServiceCollection();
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
        var hostOptions = Options.Create(new CoordinationHostOptions { Cluster = "test" });
        return new CoordinationDPoPNonceService(records, hostOptions);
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
    public async Task ValidateNonceAsync_WithoutPartition_Throws()
    {
        var service = CreateNode();

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await service.ValidateNonceAsync("nonce", CancellationToken.None)
        );
    }

    #endregion
}
