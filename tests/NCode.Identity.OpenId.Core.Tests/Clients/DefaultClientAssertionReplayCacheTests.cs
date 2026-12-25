// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Clients;

public sealed class DefaultClientAssertionReplayCacheTests : BaseTests, IAsyncLifetime
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset ExpiresWhen { get; } = Now.AddMinutes(5);

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider ServiceProvider { get; }

    public DefaultClientAssertionReplayCacheTests()
    {
        ServiceProvider = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();

    /// <summary>
    /// Creates a replay cache as one node of the deployment, sharing the provider with every other node.
    /// </summary>
    private DefaultClientAssertionReplayCache CreateNode()
    {
        var occurrences = ServiceProvider.GetRequiredService<IOccurrenceService>();
        var keyspaces = SingleNodeCoordination.CreateTenantKeyspaces();
        return new DefaultClientAssertionReplayCache(occurrences, keyspaces, TimeProvider);
    }

    private OpenIdContext CreateContext()
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns("tenant-1").Verifiable();

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        return mockContext.Object;
    }

    private static ValueTask<bool> RecordAsync(
        DefaultClientAssertionReplayCache cache,
        OpenIdContext context,
        string clientId,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken = default
    ) => cache.TryRecordAsync(context, clientId, "jti-1", expiresWhen, cancellationToken);

    #region TryRecordAsync Tests

    [Fact]
    public async Task TryRecordAsync_WhenAnotherNodeRecordedTheAssertion_RefusesIt()
    {
        var context = CreateContext();
        var nodeA = CreateNode();
        var nodeB = CreateNode();

        var first = await RecordAsync(nodeA, context, "client-1", ExpiresWhen);
        var second = await RecordAsync(nodeB, context, "client-1", ExpiresWhen);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task TryRecordAsync_ScopesTheAssertionByClient()
    {
        var context = CreateContext();
        var cache = CreateNode();

        var first = await RecordAsync(cache, context, "client-1", ExpiresWhen);
        var otherClient = await RecordAsync(cache, context, "client-2", ExpiresWhen);

        Assert.True(first);
        Assert.True(otherClient);
    }

    [Fact]
    public async Task TryRecordAsync_WhenTheAssertionHasNoExpiry_RecordsItOnce()
    {
        var context = CreateContext();
        var cache = CreateNode();

        var first = await RecordAsync(cache, context, "client-1", DateTimeOffset.MaxValue);
        var second = await RecordAsync(cache, context, "client-1", DateTimeOffset.MaxValue);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task TryRecordAsync_WhenTheAssertionHasExpired_RefusesIt()
    {
        var context = CreateStrictMock<OpenIdContext>().Object;
        var cache = CreateNode();

        var expired = Now.AddSeconds(-1);

        var recorded = await RecordAsync(cache, context, "client-1", expired);

        Assert.False(recorded);
    }

    [Fact]
    public async Task TryRecordAsync_WhenTheProviderFails_Throws()
    {
        var context = CreateContext();
        var failure = new InvalidOperationException("provider unavailable");
        var mockOccurrences = CreateStrictMock<IOccurrenceService>();
        mockOccurrences
            .Setup(x =>
                x.TryRecordAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<TimeToLive>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Throws(failure)
            .Verifiable();
        var keyspaces = SingleNodeCoordination.CreateTenantKeyspaces();
        var cache = new DefaultClientAssertionReplayCache(
            mockOccurrences.Object,
            keyspaces,
            TimeProvider
        );

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await RecordAsync(cache, context, "client-1", ExpiresWhen)
        );

        Assert.Same(failure, thrown);
    }

    #endregion
}
