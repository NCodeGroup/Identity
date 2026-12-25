// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Tokens.ProofOfPossession;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Tokens.ProofOfPossession;

public sealed class DefaultDPoPNonceServiceTests : BaseTests
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider ServiceProvider { get; }

    public DefaultDPoPNonceServiceTests()
    {
        ServiceProvider = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            ServiceProvider.Dispose();
        base.Dispose(disposing);
    }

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
        mockTenant.Setup(x => x.TenantId).Returns(tenantId);

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object);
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

        Assert.Equal(32, first.Length);
        Assert.NotEqual(first, second);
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
    public async Task ValidateNonceAsync_WhenEmpty_ReturnsFalseWithoutALookup()
    {
        var context = CreateStrictMock<OpenIdContext>().Object;
        var service = CreateNode();

        var valid = await service.ValidateNonceAsync(context, string.Empty, CancellationToken.None);

        Assert.False(valid);
    }

    #endregion
}
