// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Dispatch;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Protection;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Dispatch;

// A rotation rewraps the payloads of pending and parked jobs, so a job stays deliverable once the retired master key is
// destroyed (ADR-1407, ADR-1558).
public sealed class DispatchPayloadValueSourceTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string Secret = "secret-value";

    private static SecretOwner Tenant { get; } = SecretOwner.ForTenant(TenantId);

    private FakeKeyRingProvider Provider { get; } = new();
    private Dictionary<Guid, string> Rows { get; } = [];
    private List<string?> PagedTenants { get; } = [];
    private DispatchPayloadValueSource Source { get; }

    public DispatchPayloadValueSourceTests()
    {
        var store = CreateLooseMock<IDispatchJobStore>();
        store
            .Setup(x =>
                x.GetProtectedPayloadPageAsync(
                    It.IsAny<string?>(),
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<PageRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    string? tenantId,
                    IReadOnlyCollection<string> prefixes,
                    PageRequest _,
                    CancellationToken _
                ) =>
                {
                    PagedTenants.Add(tenantId);
                    var items = Rows.Where(row =>
                            prefixes.Any(prefix =>
                                row.Value.StartsWith(prefix, StringComparison.Ordinal)
                            )
                        )
                        .OrderBy(row => row.Key)
                        .Select(row => new DispatchJobPayload
                        {
                            JobId = row.Key,
                            ProtectedPayload = row.Value,
                        })
                        .ToList();
                    return new ValueTask<PagedResult<DispatchJobPayload>>(
                        new PagedResult<DispatchJobPayload> { Items = items, NextCursor = null }
                    );
                }
            );
        store
            .Setup(x =>
                x.UpdateProtectedPayloadAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (Guid jobId, string current, string replacement, CancellationToken _) =>
                {
                    if (!Rows.TryGetValue(jobId, out var held) || held != current)
                        return new ValueTask<bool>(false);

                    Rows[jobId] = replacement;
                    return new ValueTask<bool>(true);
                }
            );

        var manager = CreateLooseMock<IStoreManager>();
        manager.Setup(x => x.GetStore<IDispatchJobStore>()).Returns(store.Object);
        manager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var factory = CreateLooseMock<IStoreManagerFactory>();
        factory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IStoreManager>(manager.Object));

        Source = new DispatchPayloadValueSource(
            factory.Object,
            Provider,
            NullLogger<DispatchPayloadValueSource>.Instance
        );
    }

    private async ValueTask<Guid> AddJobAsync(
        DefaultDispatchPayloadProtector protector,
        CancellationToken cancellationToken
    )
    {
        var jobId = Guid.CreateVersion7();
        Rows[jobId] = await protector.ProtectAsync(
            TenantId,
            jobId,
            JsonSerializer.SerializeToElement(new { token = Secret }),
            cancellationToken
        );
        return jobId;
    }

    #region RewrapAsync Tests

    [Fact]
    public async Task RewrapAsync_AfterARotation_KeepsAPendingJobDeliverableOnceTheRetiredKeyIsDestroyed()
    {
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        var jobId = await AddJobAsync(protector, cancellationToken);
        var retired = Provider.ActiveKeyId;
        Provider.Rotate();
        var retiredKeys = new HashSet<Guid> { retired };

        var result = await Source.RewrapAsync(Tenant, retiredKeys, cancellationToken);
        var referenced = await Source.FindReferencedAsync(Tenant, retiredKeys, cancellationToken);
        Provider.Destroy(retired);
        var payload = await protector.UnprotectAsync(
            TenantId,
            jobId,
            Rows[jobId],
            cancellationToken
        );

        Assert.Equal(new ProtectedValueRewrapResult(1, 0), result);
        Assert.Empty(referenced);
        Assert.Equal(Secret, payload.GetProperty("token").GetString());
    }

    [Fact]
    public async Task RewrapAsync_WithoutARewrap_LeavesTheJobUnreadableOnceTheRetiredKeyIsDestroyed()
    {
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        var jobId = await AddJobAsync(protector, cancellationToken);
        var retired = Provider.ActiveKeyId;
        Provider.Rotate();
        var retiredKeys = new HashSet<Guid> { retired };

        var referenced = await Source.FindReferencedAsync(Tenant, retiredKeys, cancellationToken);
        Provider.Destroy(retired);

        Assert.Equal(retiredKeys, referenced);
        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await protector.UnprotectAsync(TenantId, jobId, Rows[jobId], cancellationToken)
        );
    }

    [Fact]
    public async Task RewrapAsync_WhenTheJobIsDeliveredMeanwhile_WritesNothing()
    {
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        var jobId = await AddJobAsync(protector, cancellationToken);
        var retired = Provider.ActiveKeyId;
        Provider.Rotate();
        Provider.OnRewrap = () => Rows[jobId] = string.Empty;

        var result = await Source.RewrapAsync(
            Tenant,
            new HashSet<Guid> { retired },
            cancellationToken
        );

        Assert.Equal(new ProtectedValueRewrapResult(0, 0), result);
        Assert.Equal(string.Empty, Rows[jobId]);
    }

    [Fact]
    public async Task RewrapAsync_ForThePlatform_ReadsTheJobsOfNoTenant()
    {
        var result = await Source.RewrapAsync(
            SecretOwner.Platform,
            new HashSet<Guid> { Provider.ActiveKeyId },
            CancellationToken.None
        );

        Assert.Equal(new ProtectedValueRewrapResult(0, 0), result);
        Assert.Equal([null], PagedTenants);
    }

    #endregion
}
