// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.Events;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Coordination;
using NCode.Identity.OpenId.Core.Tests;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Platform;
using NCode.Identity.OpenId.SecretProtection;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Auditing;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Secrets.Persistence.Options;
using NCode.Identity.Secrets.Persistence.Protection;
using Xunit;

namespace NCode.Identity.OpenId.Core.SecretProtection;

public sealed class OwnerRootKeyValidationServiceTests : BaseTests
{
    private static DateTimeOffset Now { get; } = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
    private static SecretOwner TenantOwner { get; } = SecretOwner.ForTenant("acme");
    private static SecretOwner OtherOwner { get; } = SecretOwner.ForTenant("globex");

    private OwnerRootKeyOptions RootKeyOptions { get; } = new();
    private FakeTimeProvider Time { get; } = new(Now);
    private Mock<IMaterializedPlatformAccessor> PlatformAccessor { get; }
    private Mock<IOwnerRootKeyManager> Manager { get; }
    private Mock<IStoreManagerFactory> StoreManagerFactory { get; }
    private Mock<IOwnerRootKeyStore> Store { get; }
    private Mock<IStoreManager> StoreManager { get; }
    private Mock<IAmbientTenantAccessor> AmbientTenantAccessor { get; }
    private Mock<IClaimService> ClaimService { get; }
    private Microsoft.Extensions.Options.IOptions<CoordinationHostOptions> HostOptions { get; } =
        SingleNodeCoordination.CreateHostOptions();
    private Mock<IEventPublisher> Publisher { get; }
    private OwnerRootKeyValidationService Service { get; }
    private List<AuditEvent> Published { get; } = [];

    public OwnerRootKeyValidationServiceTests()
    {
        PlatformAccessor = CreateStrictMock<IMaterializedPlatformAccessor>();
        Manager = CreateStrictMock<IOwnerRootKeyManager>();
        StoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        Store = CreateStrictMock<IOwnerRootKeyStore>();
        StoreManager = CreateStrictMock<IStoreManager>();
        AmbientTenantAccessor = CreateStrictMock<IAmbientTenantAccessor>();
        ClaimService = CreateStrictMock<IClaimService>();
        Publisher = CreateStrictMock<IEventPublisher>();

        Service = CreateService(ClaimService.Object);
    }

    private OwnerRootKeyValidationService CreateService(IClaimService claimService) =>
        new(
            PlatformAccessor.Object,
            Manager.Object,
            StoreManagerFactory.Object,
            AmbientTenantAccessor.Object,
            claimService,
            HostOptions,
            Publisher.Object,
            Microsoft.Extensions.Options.Options.Create(
                new SecretProtectionOptions { OwnerRootKeys = RootKeyOptions }
            ),
            Time,
            CreateLooseMock<Microsoft.Extensions.Logging.ILogger<OwnerRootKeyValidationService>>().Object
        );

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Service.Dispose();

        base.Dispose(disposing);
    }

    private static PersistedOwnerRootKey Row(SecretOwner owner) =>
        new()
        {
            OwnerType = owner.OwnerType,
            OwnerId = owner.OwnerId,
            KeyWrapperName = "aws-kms",
            KeyReference = "arn:aws:kms:us-west-2:111122223333:key/abcd",
            State = OwnerRootKeyStates.Active,
            CreatedWhen = Now.AddDays(-1),
            StateChangedWhen = Now.AddDays(-1),
        };

    private static OwnerRootKeyInfo Info(SecretOwner owner, string state, string? failure = null) =>
        new(
            owner,
            "aws-kms",
            "arn:aws:kms:us-west-2:111122223333:key/abcd",
            state,
            Now.AddDays(-1),
            Now,
            Now,
            failure is null ? null : Now,
            failure
        );

    private void SetupClaim(bool claimed)
    {
        var hostOptions = SingleNodeCoordination.CreateHostOptions();
        var name = PeriodicPassClaims.CreateName(
            hostOptions.Value,
            OwnerRootKeyValidationService.PassName
        );
        var window = TimeWindow.Containing(Now, RootKeyOptions.RetryInterval);
        var status = claimed ? ClaimStatus.Claimed : ClaimStatus.Taken;
        ClaimService
            .Setup(x =>
                x.TryClaimAsync(
                    name,
                    window,
                    It.IsAny<TimeToLive>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(status)
            .Verifiable(Times.Once());

        // A pass that claims the window validates in an unscoped scope.
        if (claimed)
        {
            AmbientTenantAccessor
                .Setup(x => x.BeginUnscoped("owner root key validation"))
                .Returns(Mock.Of<IDisposable>())
                .Verifiable(Times.Once());
        }
    }

    private void SetupDuePage(params PersistedOwnerRootKey[] rows)
    {
        StoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .Returns(() => new ValueTask<IStoreManager>(StoreManager.Object))
            .Verifiable();
        StoreManager
            .Setup(x => x.GetStore<IOwnerRootKeyStore>())
            .Returns(Store.Object)
            .Verifiable();
        StoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        Store
            .Setup(x =>
                x.GetDuePageAsync(
                    Now - RootKeyOptions.ValidationInterval,
                    Now - RootKeyOptions.RetryInterval,
                    It.Is<PageRequest>(page => page.Cursor == null),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                new ValueTask<PagedResult<PersistedOwnerRootKey>>(
                    new PagedResult<PersistedOwnerRootKey> { Items = rows, NextCursor = null }
                )
            )
            .Verifiable();
    }

    private void SetupPublisher() =>
        Publisher
            .Setup(x => x.PublishAsync(It.IsAny<AuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEvent, CancellationToken>((e, _) => Published.Add(e))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupValidate(SecretOwner owner, OwnerRootKeyValidation validation) =>
        Manager
            .Setup(x => x.ValidateAsync(owner, It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<OwnerRootKeyValidation>(validation))
            .Verifiable();

    private static MasterKeyRewrapResult NoRewrap { get; } = new(0, 0, 0, 0);

    [Fact]
    public async Task Run_WhenTheWindowIsTaken_RunsNothing()
    {
        SetupClaim(claimed: false);

        await Service.RunAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Run_OnTwoNodesInOneWindow_RunsOnePass()
    {
        SetupDuePage();
        var scope = Mock.Of<IDisposable>();
        AmbientTenantAccessor
            .Setup(x => x.BeginUnscoped("owner root key validation"))
            .Returns(scope)
            .Verifiable(Times.Once());
        await using var serviceProvider = SingleNodeCoordination.CreateServiceProvider(Time);
        var claimService = serviceProvider.GetRequiredService<IClaimService>();
        using var first = CreateService(claimService);
        using var second = CreateService(claimService);

        await first.RunAsync(CancellationToken.None);
        await second.RunAsync(CancellationToken.None);

        Assert.Single(AmbientTenantAccessor.Invocations);
    }

    [Fact]
    public async Task Run_ValidatesEachDueOwnerInItsOwnTryBlock()
    {
        SetupClaim(claimed: true);
        SetupDuePage(Row(TenantOwner), Row(OtherOwner));
        Manager
            .Setup(x => x.ValidateAsync(TenantOwner, It.IsAny<CancellationToken>()))
            .Returns(
                new ValueTask<OwnerRootKeyValidation>(
                    Task.FromException<OwnerRootKeyValidation>(
                        new InvalidOperationException("boom")
                    )
                )
            )
            .Verifiable();
        SetupValidate(
            OtherOwner,
            new OwnerRootKeyValidation(
                Info(OtherOwner, OwnerRootKeyStates.Active),
                null,
                null,
                NoRewrap
            )
        );

        await Service.RunAsync(CancellationToken.None);

        Assert.Empty(Published);
    }

    [Fact]
    public async Task Run_AnUnavailableChange_PublishesRootKeyUnavailableWithAFailureOutcome()
    {
        SetupClaim(claimed: true);
        SetupDuePage(Row(TenantOwner));
        SetupPublisher();
        SetupValidate(
            TenantOwner,
            new OwnerRootKeyValidation(
                Info(TenantOwner, OwnerRootKeyStates.Unavailable, "AccessDenied: revoked"),
                RootKeyChanges.Unavailable,
                null,
                NoRewrap
            )
        );

        await Service.RunAsync(CancellationToken.None);

        var auditEvent = Assert.IsType<RootKeyAuditEvent>(Assert.Single(Published));
        Assert.Equal("root_key.unavailable", auditEvent.EventName);
        Assert.Equal(AuditOutcome.Failure, auditEvent.Outcome);
        Assert.Equal(RootKeyChangeReasons.ValidationFailed, auditEvent.Reason);
        Assert.Equal("AccessDenied: revoked", auditEvent.Failure);
        Assert.Equal("acme", auditEvent.TenantId);
        Assert.Equal(AuditEventSources.OpenId, auditEvent.EventSource);
        Assert.Equal(AuditActor.System, auditEvent.Actor);
    }

    [Fact]
    public async Task Run_ARestoredChange_PublishesRootKeyRestored()
    {
        SetupClaim(claimed: true);
        SetupDuePage(Row(TenantOwner));
        SetupPublisher();
        SetupValidate(
            TenantOwner,
            new OwnerRootKeyValidation(
                Info(TenantOwner, OwnerRootKeyStates.Active),
                RootKeyChanges.Restored,
                null,
                NoRewrap
            )
        );

        await Service.RunAsync(CancellationToken.None);

        var auditEvent = Assert.IsType<RootKeyAuditEvent>(Assert.Single(Published));
        Assert.Equal("root_key.restored", auditEvent.EventName);
        Assert.Equal(AuditOutcome.Success, auditEvent.Outcome);
        Assert.Equal(RootKeyChangeReasons.ValidationSucceeded, auditEvent.Reason);
        Assert.Null(auditEvent.Failure);
    }

    [Fact]
    public async Task Run_ARotation_PublishesMasterKeyRotatedWithTheRootKeyChangedReason()
    {
        SetupClaim(claimed: true);
        SetupDuePage(Row(TenantOwner));
        SetupPublisher();
        var retired = new MasterKeyInfo(
            Guid.NewGuid(),
            TenantOwner,
            1,
            Now.AddDays(-30),
            Now,
            "local",
            "root",
            null
        );
        var active = new MasterKeyInfo(
            Guid.NewGuid(),
            TenantOwner,
            2,
            Now,
            null,
            "aws-kms",
            "root",
            null
        )
        {
            RootKeyReference = "arn:aws:kms:us-west-2:111122223333:key/abcd",
            RootKeyAccessIdentity = "arn:aws:iam::111122223333:role/tenant-key-access",
        };
        SetupValidate(
            TenantOwner,
            new OwnerRootKeyValidation(
                Info(TenantOwner, OwnerRootKeyStates.Active),
                null,
                new MasterKeyRotation(TenantOwner, active, retired),
                NoRewrap
            )
        );

        await Service.RunAsync(CancellationToken.None);

        var auditEvent = Assert.IsType<MasterKeyAuditEvent>(Assert.Single(Published));
        Assert.Equal("master_key.rotated", auditEvent.EventName);
        Assert.Equal(MasterKeyChangeReasons.RootKeyChanged, auditEvent.Reason);
        Assert.Equal(active, auditEvent.Key);
        Assert.Equal(retired, auditEvent.RetiredKey);
    }

    [Fact]
    public async Task Run_WithNoChange_PublishesNothing()
    {
        SetupClaim(claimed: true);
        SetupDuePage(Row(TenantOwner));
        SetupValidate(
            TenantOwner,
            new OwnerRootKeyValidation(
                Info(TenantOwner, OwnerRootKeyStates.Active),
                null,
                null,
                NoRewrap
            )
        );

        await Service.RunAsync(CancellationToken.None);

        Assert.Empty(Published);
    }

    [Fact]
    public async Task Run_WhenThePublisherFails_StillHandlesTheNextOwner()
    {
        SetupClaim(claimed: true);
        SetupDuePage(Row(TenantOwner), Row(OtherOwner));
        Publisher
            .Setup(x => x.PublishAsync(It.IsAny<AuditEvent>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask(Task.FromException(new InvalidOperationException("down"))))
            .Verifiable(Times.Once());
        SetupValidate(
            TenantOwner,
            new OwnerRootKeyValidation(
                Info(TenantOwner, OwnerRootKeyStates.Unavailable, "failure"),
                RootKeyChanges.Unavailable,
                null,
                NoRewrap
            )
        );
        SetupValidate(
            OtherOwner,
            new OwnerRootKeyValidation(
                Info(OtherOwner, OwnerRootKeyStates.Active),
                null,
                null,
                NoRewrap
            )
        );

        await Service.RunAsync(CancellationToken.None);
    }
}
