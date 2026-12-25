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

public sealed class DefaultDPoPProofReplayCacheTests : BaseTests, IAsyncLifetime
{
    private static DateTimeOffset Now { get; } = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset ExpiresWhen { get; } = Now.AddMinutes(5);

    private FakeTimeProvider TimeProvider { get; } = new(Now);

    private ServiceProvider ServiceProvider { get; }

    public DefaultDPoPProofReplayCacheTests()
    {
        ServiceProvider = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();

    /// <summary>
    /// Creates a replay cache as one node of the deployment, sharing the provider with every other node.
    /// </summary>
    private DefaultDPoPProofReplayCache CreateNode()
    {
        var occurrences = ServiceProvider.GetRequiredService<IOccurrenceService>();
        var keyspaces = SingleNodeCoordination.CreateTenantKeyspaces();
        return new DefaultDPoPProofReplayCache(occurrences, keyspaces, TimeProvider);
    }

    private static ValueTask<bool> RecordAsync(
        DefaultDPoPProofReplayCache cache,
        OpenIdContext context,
        string thumbprint,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken = default
    ) => cache.TryRecordAsync(context, thumbprint, "jti-1", expiresWhen, cancellationToken);

    private OpenIdContext CreateContext(string tenantId)
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns(tenantId).Verifiable();

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        return mockContext.Object;
    }

    #region TryRecordAsync Tests

    [Fact]
    public async Task TryRecordAsync_WhenAnotherNodeRecordedTheProof_RefusesIt()
    {
        var context = CreateContext("tenant-1");
        var nodeA = CreateNode();
        var nodeB = CreateNode();

        var first = await RecordAsync(nodeA, context, "thumbprint-1", ExpiresWhen);
        var second = await RecordAsync(nodeB, context, "thumbprint-1", ExpiresWhen);

        Assert.True(first);
        Assert.False(second);
    }

    [Fact]
    public async Task TryRecordAsync_ScopesTheProofByTenantAndKey()
    {
        var cache = CreateNode();
        var tenant1 = CreateContext("tenant-1");
        var tenant2 = CreateContext("tenant-2");

        var first = await RecordAsync(cache, tenant1, "thumbprint-1", ExpiresWhen);
        var otherTenant = await RecordAsync(cache, tenant2, "thumbprint-1", ExpiresWhen);
        var otherKey = await RecordAsync(cache, tenant1, "thumbprint-2", ExpiresWhen);

        Assert.True(first);
        Assert.True(otherTenant);
        Assert.True(otherKey);
    }

    [Fact]
    public async Task TryRecordAsync_WhenTheRecordExpired_RecordsTheProofAgain()
    {
        var context = CreateContext("tenant-1");
        var cache = CreateNode();

        var elapsed = TimeSpan.FromMinutes(6);

        var first = await RecordAsync(cache, context, "thumbprint-1", ExpiresWhen);
        TimeProvider.Advance(elapsed);
        var laterNow = TimeProvider.GetUtcNow();
        var laterExpiresWhen = laterNow.AddMinutes(5);
        var later = await RecordAsync(cache, context, "thumbprint-1", laterExpiresWhen);

        Assert.True(first);
        Assert.True(later);
    }

    [Fact]
    public async Task TryRecordAsync_WhenTheProofHasExpired_RefusesItWithoutRecording()
    {
        var context = CreateStrictMock<OpenIdContext>().Object;
        var cache = CreateNode();

        var recorded = await RecordAsync(cache, context, "thumbprint-1", Now);

        Assert.False(recorded);
    }

    [Fact]
    public async Task TryRecordAsync_WhenTheProviderFails_Throws()
    {
        var context = CreateContext("tenant-1");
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
        var cache = new DefaultDPoPProofReplayCache(
            mockOccurrences.Object,
            keyspaces,
            TimeProvider
        );

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await RecordAsync(cache, context, "thumbprint-1", ExpiresWhen)
        );

        Assert.Same(failure, thrown);
    }

    [Fact]
    public async Task TryRecordAsync_WhenPresentedConcurrently_RecordsTheProofExactlyOnce()
    {
        const int presentations = 8;
        var context = CreateContext("tenant-1");
        var gate = new TaskCompletionSource();
        var nodes = Enumerable.Range(0, presentations).Select(_ => CreateNode()).ToArray();

        var tasks = nodes
            .Select(async node =>
            {
                await gate.Task;
                return await RecordAsync(node, context, "thumbprint-1", ExpiresWhen);
            })
            .ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, results.Count(recorded => recorded));
    }

    #endregion
}
