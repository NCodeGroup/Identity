// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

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
// destroyed, and a job whose payload is not rewrapped keeps its key (ADR-1407, ADR-1558).
public sealed class DispatchPayloadValueSourceTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string Secret = "secret-value";

    private static SecretOwner Tenant { get; } = SecretOwner.ForTenant(TenantId);

    private FakeKeyRingProvider Provider { get; } = new();
    private Dictionary<Guid, string> Rows { get; } = [];
    private List<string?> PagedTenants { get; } = [];
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IDispatchJobStore> MockStore { get; }
    private DispatchPayloadValueSource Source { get; }

    public DispatchPayloadValueSourceTests()
    {
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockStoreManager = CreateStrictMock<IStoreManager>();
        MockStore = CreateStrictMock<IDispatchJobStore>();

        Source = new DispatchPayloadValueSource(
            MockStoreManagerFactory.Object,
            Provider,
            NullLogger<DispatchPayloadValueSource>.Instance
        );
    }

    #region Helpers

    // Each page is read through a store manager of its own, and holds every row whose payload starts with a prefix.
    private void SetupPages()
    {
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IDispatchJobStore>())
            .Returns(MockStore.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        MockStore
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
            )
            .Verifiable();
    }

    // A row's payload is replaced only while the row still holds the payload that was read.
    private void SetupUpdates() =>
        MockStore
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
            )
            .Verifiable();

    private async ValueTask<Guid> AddJobAsync(
        DefaultDispatchPayloadProtector protector,
        string token,
        CancellationToken cancellationToken
    )
    {
        var jobId = Guid.CreateVersion7();
        Rows[jobId] = await protector.ProtectAsync(
            TenantId,
            jobId,
            JsonSerializer.SerializeToElement(new { token }),
            cancellationToken
        );
        return jobId;
    }

    #endregion

    #region RewrapAsync Tests

    [Fact]
    public async Task RewrapAsync_AfterARotation_KeepsAPendingJobDeliverableOnceTheRetiredKeyIsDestroyed()
    {
        SetupPages();
        SetupUpdates();
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        var jobId = await AddJobAsync(protector, Secret, cancellationToken);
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
    public async Task RewrapAsync_WhenTheJobIsDeliveredMeanwhile_WritesNothing()
    {
        SetupPages();
        SetupUpdates();
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        var jobId = await AddJobAsync(protector, Secret, cancellationToken);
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
    public async Task RewrapAsync_WhenTheRetiredKeyIsDestroyed_CountsEveryJobOfThePageFailed()
    {
        SetupPages();
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        await AddJobAsync(protector, "first-secret", cancellationToken);
        await AddJobAsync(protector, "second-secret", cancellationToken);
        var retired = Provider.ActiveKeyId;
        Provider.Rotate();
        Provider.Destroy(retired);

        var result = await Source.RewrapAsync(
            Tenant,
            new HashSet<Guid> { retired },
            cancellationToken
        );

        Assert.Equal(new ProtectedValueRewrapResult(0, 2), result);
    }

    [Fact]
    public async Task RewrapAsync_WhenAPayloadFailsItsContextCheck_CountsItFailedAndRewrapsTheOthers()
    {
        SetupPages();
        SetupUpdates();
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        var firstId = await AddJobAsync(protector, "first-secret", cancellationToken);
        await AddJobAsync(protector, "second-secret", cancellationToken);
        // A payload in another job's row was protected for the first job alone.
        Rows[Guid.CreateVersion7()] = Rows[firstId];
        var retired = Provider.ActiveKeyId;
        Provider.Rotate();

        var result = await Source.RewrapAsync(
            Tenant,
            new HashSet<Guid> { retired },
            cancellationToken
        );

        Assert.Equal(new ProtectedValueRewrapResult(2, 1), result);
    }

    [Fact]
    public async Task RewrapAsync_WhenAJobsRowCannotBeWritten_CountsItFailedAndRewrapsTheOthers()
    {
        SetupPages();
        SetupUpdates();
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        var firstId = await AddJobAsync(protector, "first-secret", cancellationToken);
        await AddJobAsync(protector, "second-secret", cancellationToken);
        var retired = Provider.ActiveKeyId;
        Provider.Rotate();
        var exception = new InvalidOperationException("The connection was closed.");
        MockStore
            .Setup(x =>
                x.UpdateProtectedPayloadAsync(
                    firstId,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(exception)
            .Verifiable();

        var result = await Source.RewrapAsync(
            Tenant,
            new HashSet<Guid> { retired },
            cancellationToken
        );

        Assert.Equal(new ProtectedValueRewrapResult(1, 1), result);
    }

    [Fact]
    public async Task RewrapAsync_ForThePlatform_ReadsTheJobsOfNoTenant()
    {
        SetupPages();

        var result = await Source.RewrapAsync(
            SecretOwner.Platform,
            new HashSet<Guid> { Provider.ActiveKeyId },
            CancellationToken.None
        );

        Assert.Equal(new ProtectedValueRewrapResult(0, 0), result);
        Assert.Equal([null], PagedTenants);
    }

    [Fact]
    public async Task RewrapAsync_ForATeam_ReturnsNoneWithoutReadingAPage()
    {
        var team = new SecretOwner(SecretOwnerTypes.Team, "team-1");

        var result = await Source.RewrapAsync(
            team,
            new HashSet<Guid> { Provider.ActiveKeyId },
            CancellationToken.None
        );

        Assert.Equal(ProtectedValueRewrapResult.None, result);
    }

    #endregion

    #region FindReferencedAsync Tests

    [Fact]
    public async Task FindReferencedAsync_WhenAPendingJobIsNotRewrapped_NamesTheRetiredKey()
    {
        SetupPages();
        var cancellationToken = CancellationToken.None;
        var protector = new DefaultDispatchPayloadProtector(Provider);
        await AddJobAsync(protector, Secret, cancellationToken);
        var retired = Provider.ActiveKeyId;
        Provider.Rotate();
        var retiredKeys = new HashSet<Guid> { retired };

        var referenced = await Source.FindReferencedAsync(Tenant, retiredKeys, cancellationToken);

        Assert.Equal(retiredKeys, referenced);
    }

    #endregion
}
