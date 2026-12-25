// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Tokens.ProofOfPossession;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Tokens.ProofOfPossession;

public sealed class DefaultDPoPNonceServiceTests : BaseTests, IAsyncLifetime
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider ServiceProvider { get; }

    public DefaultDPoPNonceServiceTests()
    {
        ServiceProvider = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();

    /// <summary>
    /// Creates a nonce service as one node of the deployment, sharing the provider with every other node.
    /// </summary>
    private DefaultDPoPNonceService CreateNode()
    {
        var records = ServiceProvider.GetRequiredService<IRecordService>();
        var keyspaces = SingleNodeCoordination.CreateTenantKeyspaces();
        return new DefaultDPoPNonceService(records, keyspaces);
    }

    private OpenIdContext CreateContext(string tenantId)
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns(tenantId).Verifiable();

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        return mockContext.Object;
    }

    #region IssueNonceAsync Tests

    [Fact]
    public async Task IssueNonceAsync_WhenCalledTwice_IssuesDistinctNonces()
    {
        var context = CreateContext("tenant-1");
        var service = CreateNode();

        var first = await service.IssueNonceAsync(context, CancellationToken.None);
        var second = await service.IssueNonceAsync(context, CancellationToken.None);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task IssueNonceAsync_ReturnsA32CharacterNonce()
    {
        var context = CreateContext("tenant-1");
        var service = CreateNode();

        var nonce = await service.IssueNonceAsync(context, CancellationToken.None);

        Assert.Equal(32, nonce.Length);
    }

    [Fact]
    public async Task IssueNonceAsync_WhenTheProviderFails_Throws()
    {
        var context = CreateContext("tenant-1");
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
        var keyspaces = SingleNodeCoordination.CreateTenantKeyspaces();
        var service = new DefaultDPoPNonceService(mockRecords.Object, keyspaces);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.IssueNonceAsync(context, CancellationToken.None)
        );

        Assert.Same(failure, thrown);
    }

    #endregion

    #region ValidateNonceAsync Tests

    [Fact]
    public async Task ValidateNonceAsync_WhenAnotherNodeIssuedTheNonce_AcceptsItEachTime()
    {
        var context = CreateContext("tenant-1");
        var nodeA = CreateNode();
        var nodeB = CreateNode();

        var nonce = await nodeA.IssueNonceAsync(context, CancellationToken.None);
        var first = await nodeB.ValidateNonceAsync(context, nonce, CancellationToken.None);
        var second = await nodeB.ValidateNonceAsync(context, nonce, CancellationToken.None);

        Assert.True(first);
        Assert.True(second);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenTheNonceWasNeverIssued_RefusesItEachTime()
    {
        var context = CreateContext("tenant-1");
        var service = CreateNode();

        var first = await service.ValidateNonceAsync(context, "nonce-1", CancellationToken.None);
        var second = await service.ValidateNonceAsync(context, "nonce-1", CancellationToken.None);

        Assert.False(first);
        Assert.False(second);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenAnotherTenantIssuedTheNonce_RefusesIt()
    {
        var service = CreateNode();
        var issuingContext = CreateContext("tenant-1");
        var otherContext = CreateContext("tenant-2");

        var nonce = await service.IssueNonceAsync(issuingContext, CancellationToken.None);
        var valid = await service.ValidateNonceAsync(otherContext, nonce, CancellationToken.None);

        Assert.False(valid);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenFiveMinutesPassed_RefusesTheNonce()
    {
        var context = CreateContext("tenant-1");
        var service = CreateNode();
        var lifetime = TimeSpan.FromMinutes(5);

        var nonce = await service.IssueNonceAsync(context, CancellationToken.None);
        TimeProvider.Advance(lifetime);
        var valid = await service.ValidateNonceAsync(context, nonce, CancellationToken.None);

        Assert.False(valid);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenJustBeforeFiveMinutesPassed_AcceptsTheNonce()
    {
        var context = CreateContext("tenant-1");
        var service = CreateNode();
        var almostLifetime = TimeSpan.FromMinutes(5) - TimeSpan.FromTicks(1);

        var nonce = await service.IssueNonceAsync(context, CancellationToken.None);
        TimeProvider.Advance(almostLifetime);
        var valid = await service.ValidateNonceAsync(context, nonce, CancellationToken.None);

        Assert.True(valid);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenTheProviderFails_Throws()
    {
        var context = CreateContext("tenant-1");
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
        var keyspaces = SingleNodeCoordination.CreateTenantKeyspaces();
        var service = new DefaultDPoPNonceService(mockRecords.Object, keyspaces);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.ValidateNonceAsync(context, "nonce-1", CancellationToken.None)
        );

        Assert.Same(failure, thrown);
    }

    [Fact]
    public async Task ValidateNonceAsync_WhenEmpty_ReturnsFalseWithoutALookup()
    {
        var context = CreateStrictMock<OpenIdContext>().Object;
        var service = CreateNode();

        var valid = await service.ValidateNonceAsync(context, string.Empty, CancellationToken.None);

        Assert.False(valid);
    }

    #endregion
}
