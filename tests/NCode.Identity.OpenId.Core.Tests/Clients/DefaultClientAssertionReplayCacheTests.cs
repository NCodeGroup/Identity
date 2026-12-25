// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Clients;

public sealed class DefaultClientAssertionReplayCacheTests : BaseTests
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset ExpiresWhen { get; } = Now.AddMinutes(5);

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider ServiceProvider { get; }

    private OpenIdContext Context { get; }

    public DefaultClientAssertionReplayCacheTests()
    {
        ServiceProvider = SingleNodeCoordination.CreateServiceProvider(TimeProvider);

        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns("tenant-1");

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object);
        Context = mockContext.Object;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            ServiceProvider.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>
    /// Creates a replay cache as one node of the deployment, sharing the provider with every other node.
    /// </summary>
    private DefaultClientAssertionReplayCache CreateNode()
    {
        var occurrences = ServiceProvider.GetRequiredService<IOccurrenceService>();
        var keyspaces = SingleNodeCoordination.CreateTenantKeyspaces();
        return new DefaultClientAssertionReplayCache(occurrences, keyspaces, TimeProvider);
    }

    private ValueTask<bool> RecordAsync(
        DefaultClientAssertionReplayCache cache,
        string clientId,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken = default
    ) => cache.TryRecordAsync(Context, clientId, "jti-1", expiresWhen, cancellationToken);

    #region TryRecordAsync Tests

    [Fact]
    public async Task TryRecordAsync_WhenAnotherNodeRecordedTheAssertion_RefusesIt()
    {
        var nodeA = CreateNode();
        var nodeB = CreateNode();

        var first = await RecordAsync(nodeA, "client-1", ExpiresWhen);
        var second = await RecordAsync(nodeB, "client-1", ExpiresWhen);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task TryRecordAsync_ScopesTheAssertionByClient()
    {
        var cache = CreateNode();

        var first = await RecordAsync(cache, "client-1", ExpiresWhen);
        var otherClient = await RecordAsync(cache, "client-2", ExpiresWhen);

        Assert.True(first);
        Assert.True(otherClient);
    }

    [Fact]
    public async Task TryRecordAsync_WhenTheAssertionHasNoExpiry_RecordsItOnce()
    {
        var cache = CreateNode();

        var first = await RecordAsync(cache, "client-1", DateTimeOffset.MaxValue);
        var second = await RecordAsync(cache, "client-1", DateTimeOffset.MaxValue);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task TryRecordAsync_WhenTheAssertionHasExpired_RefusesIt()
    {
        var cache = CreateNode();

        var expired = Now.AddSeconds(-1);

        var recorded = await RecordAsync(cache, "client-1", expired);

        Assert.False(recorded);
    }

    #endregion
}
