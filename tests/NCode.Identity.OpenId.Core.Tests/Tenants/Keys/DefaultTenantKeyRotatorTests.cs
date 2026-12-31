// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Core.Tests;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants.Keys;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tenants.Keys;

public sealed class DefaultTenantKeyRotatorTests : BaseTests
{
    private const string TenantId = "acme";
    private const string TeamId = "platform";
    private static DateTimeOffset Now { get; } = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private OpenIdOptions OpenIdOptions { get; } = new();
    private Mock<ITenantKeyPolicy> MockPolicy { get; }
    private Mock<ITenantKeyRolloverPlanner> MockPlanner { get; }
    private Mock<ITenantKeyRollover> MockRollover { get; }
    private Mock<IEffectiveSettingsResolver> MockEffectiveSettingsResolver { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IRemoteSecretDestroyer> MockRemoteSecretDestroyer { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<ITenantStore> MockTenantStore { get; }
    private Mock<IReadOnlySettingCollection> MockSettings { get; }
    private TenantKeyRotation? PlannedRotation { get; set; }
    private DefaultTenantKeyRotator Rotator { get; }

    public DefaultTenantKeyRotatorTests()
    {
        MockPolicy = CreateStrictMock<ITenantKeyPolicy>();
        MockPlanner = CreateStrictMock<ITenantKeyRolloverPlanner>();
        MockRollover = CreateStrictMock<ITenantKeyRollover>();
        MockEffectiveSettingsResolver = CreateStrictMock<IEffectiveSettingsResolver>();
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockRemoteSecretDestroyer = CreateStrictMock<IRemoteSecretDestroyer>();
        MockStoreManager = CreateStrictMock<IStoreManager>();
        MockTenantStore = CreateStrictMock<ITenantStore>();
        MockSettings = CreateLooseMock<IReadOnlySettingCollection>();
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TenantKeyLifetime))
            .Returns(TimeSpan.FromDays(90))
            .Verifiable(Times.AtMost(int.MaxValue));
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TenantKeyActivationDelay))
            .Returns(TimeSpan.FromDays(2))
            .Verifiable(Times.AtMost(int.MaxValue));
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TenantKeyRetirementGrace))
            .Returns(TimeSpan.FromDays(7))
            .Verifiable(Times.AtMost(int.MaxValue));
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.ClockSkew))
            .Returns(TimeSpan.FromMinutes(5))
            .Verifiable(Times.AtMost(int.MaxValue));

        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<ITenantStore>())
            .Returns(MockTenantStore.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.DisposeAsync())
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.AtMost(int.MaxValue));

        Rotator = new DefaultTenantKeyRotator(
            Options.Create(OpenIdOptions),
            MockPolicy.Object,
            MockPlanner.Object,
            MockRollover.Object,
            MockEffectiveSettingsResolver.Object,
            MockStoreManagerFactory.Object,
            MockRemoteSecretDestroyer.Object,
            new FakeTimeProvider(Now)
        );
    }

    #region RotateAsync Tests

    [Fact]
    public async Task RotateAsync_WhenTheKeyIsRotatable_ReturnsTheSuccessorAndTheRotatedKey()
    {
        var old = CreateSecret("old");
        var successor = CreateSecret("next");
        var plan = new TenantKeyRolloverPlan { Now = Now };
        plan.Retirements.Add(
            new TenantKeyRetirement
            {
                Secret = old,
                ActivatesWhen = old.ActivatesWhen,
                RetiresWhen = Now,
                ExpiresWhen = Now.AddDays(7),
                Reason = TenantKeyChangeReasons.Rotated,
            }
        );
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan(plan);
        SetupApply(old, successor);
        SetupSave();

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.Rotated, result.Status);
        Assert.Equal(successor, result.Successor);
        Assert.Equal(old, result.Rotated);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task RotateAsync_WhenThePlanLeavesTheKeyAsItWas_ReportsNoRotatedKey()
    {
        var old = CreateSecret("old");
        var successor = CreateSecret("next");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, successor);
        SetupSave();

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.Rotated, result.Status);
        Assert.Equal(successor, result.Successor);
        Assert.Null(result.Rotated);
    }

    [Fact]
    public async Task RotateAsync_WhenTheKeyIsRotatable_PlansTheRotationOfThatKey()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old);
        SetupSave();

        await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.NotNull(PlannedRotation);
        Assert.Equal(old, PlannedRotation.Value.Secret);
    }

    [Fact]
    public async Task RotateAsync_WhenTheSecretIsMissing_ReturnsNotFound()
    {
        SetupTenant(secrets: [CreateSecret("other")]);

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.NotFound, result.Status);
    }

    [Fact]
    public async Task RotateAsync_WhenTheTokenDiffers_ReturnsConflict()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);

        var result = await Rotator.RotateAsync(
            CreateRequest(token: "stale-" + old.ConcurrencyToken),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.Conflict, result.Status);
    }

    [Fact]
    public async Task RotateAsync_WhenTheCustodyIsFenced_ReturnsFenced()
    {
        SetupTenant(TenantKeyCustody.Outgoing, CreateSecret("old"));

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.Fenced, result.Status);
    }

    [Fact]
    public async Task RotateAsync_WhenTheKeyCannotBeDescribed_ReturnsNotRotatable()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, null);

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.NotRotatable, result.Status);
        Assert.NotNull(result.Problem);
    }

    [Fact]
    public async Task RotateAsync_WhenTheHandOverIsInThePast_ReturnsInvalidInstants()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();

        var result = await Rotator.RotateAsync(
            CreateRequest(activatesWhen: Now.AddMinutes(-10)),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.InvalidInstants, result.Status);
        Assert.Equal("activatesWhen is in the past.", result.Problem);
    }

    [Fact]
    public async Task RotateAsync_WhenTheInstantsAreOmitted_UsesTheTenantsDelayAndLifetime()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old);
        SetupSave();

        await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.NotNull(PlannedRotation);
        Assert.Equal(Now.AddDays(2), PlannedRotation.Value.ActivatesWhen);
        Assert.Equal(Now.AddDays(92), PlannedRotation.Value.RetiresWhen);
        Assert.Equal(TimeSpan.FromDays(7), PlannedRotation.Value.RetirementGrace);
        Assert.Equal(SecretManagers.TenantKeyRollover, PlannedRotation.Value.ManagedBy);
    }

    [Fact]
    public async Task RotateAsync_WhenAutomaticRolloverIsTrue_GivesTheSuccessorKeyRollover()
    {
        var old = CreateSecret("old", managedBy: null);
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old);
        SetupSave();

        await Rotator.RotateAsync(CreateRequest(automaticRollover: true), CancellationToken.None);

        Assert.NotNull(PlannedRotation);
        Assert.Equal(SecretManagers.KeyRollover, PlannedRotation.Value.ManagedBy);
    }

    [Fact]
    public async Task RotateAsync_WhenTheSaveLosesTheRace_DestroysTheSuccessorAndRethrows()
    {
        var old = CreateSecret("old");
        var successor = CreateSecret("next");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, successor);
        SetupSave(new StoreConcurrencyException());
        SetupDestroy(successor);

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Rotator.RotateAsync(CreateRequest(), CancellationToken.None)
        );
    }

    [Fact]
    public async Task RotateAsync_WhenTheSaveFailsWithoutAConflict_LeavesTheSuccessorAndRethrows()
    {
        // A save whose acknowledgement is lost fails after the database committed, so the successor may be named by a
        // stored secret: the destroyer is strict, and a destroyed key fails the test.
        var old = CreateSecret("old");
        var successor = CreateSecret("next");
        var failure = new InvalidOperationException("save failed");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, successor);
        SetupSave(failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Rotator.RotateAsync(CreateRequest(), CancellationToken.None)
        );

        Assert.Same(failure, exception);
    }

    [Fact]
    public async Task RotateAsync_WhenTheSaveIsCanceled_LeavesTheSuccessorAndRethrows()
    {
        // A cancellation can arrive after the database committed, so the successor may be named by a stored secret: the
        // destroyer is strict, and a destroyed key fails the test.
        var old = CreateSecret("old");
        var successor = CreateSecret("next");
        var canceled = new OperationCanceledException();
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, successor);
        SetupSave(canceled);

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await Rotator.RotateAsync(CreateRequest(), CancellationToken.None)
        );

        Assert.Same(canceled, exception);
    }

    [Fact]
    public async Task RotateAsync_WhenThePlanRetiresAPendingKey_ReportsItAsRetired()
    {
        var old = CreateSecret("old");
        var pending = CreateSecret("pending");
        var successor = CreateSecret("next");
        var plan = new TenantKeyRolloverPlan { Now = Now };
        plan.Retirements.Add(
            new TenantKeyRetirement
            {
                Secret = pending,
                ActivatesWhen = pending.ActivatesWhen,
                RetiresWhen = Now,
                ExpiresWhen = Now.AddDays(7),
                Reason = TenantKeyChangeReasons.Rotated,
            }
        );
        SetupTenant(secrets: [old, pending]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan(plan);
        SetupApply(old, pending, successor);
        SetupSave();

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.Rotated, result.Status);
        Assert.Equal(successor, result.Successor);
        Assert.Equal<PersistedSecret>([pending], result.Retired);
    }

    [Fact]
    public async Task RotateAsync_WhenTheKeyHasRetired_ReturnsNotRotatable()
    {
        var old = TenantKeyTestData.CreateSecret(
            "old",
            Now.AddDays(-100),
            Now.AddDays(-30),
            Now,
            Now.AddDays(7)
        );
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.NotRotatable, result.Status);
        Assert.Equal(
            "The key no longer signs or encrypts, so it has nothing to hand over.",
            result.Problem
        );
    }

    [Fact]
    public async Task RotateAsync_WhenTheKeyHasExpired_ReturnsNotRotatable()
    {
        var old = TenantKeyTestData.CreateSecret(
            "old",
            Now.AddDays(-100),
            Now.AddDays(-30),
            Now.AddDays(60),
            Now.AddDays(-1)
        );
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.NotRotatable, result.Status);
        Assert.Equal(
            "The key no longer signs or encrypts, so it has nothing to hand over.",
            result.Problem
        );
    }

    [Fact]
    public async Task RotateAsync_WhenTheRetirementIsAtTheHandOver_ReturnsInvalidInstants()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        var handOver = Now.AddDays(3);

        var result = await Rotator.RotateAsync(
            CreateRequest(activatesWhen: handOver, retiresWhen: handOver),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.InvalidInstants, result.Status);
        Assert.Equal("retiresWhen must be after activatesWhen.", result.Problem);
    }

    [Fact]
    public async Task RotateAsync_WhenTheRetirementIsBeforeTheHandOver_ReturnsInvalidInstants()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();

        var result = await Rotator.RotateAsync(
            CreateRequest(activatesWhen: Now.AddDays(3), retiresWhen: Now.AddDays(2)),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.InvalidInstants, result.Status);
        Assert.Equal("retiresWhen must be after activatesWhen.", result.Problem);
    }

    [Fact]
    public async Task RotateAsync_WhenTheHandOverIsNow_RotatesTheKey()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, CreateSecret("next"));
        SetupSave();

        var result = await Rotator.RotateAsync(
            CreateRequest(activatesWhen: Now),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.Rotated, result.Status);
        Assert.NotNull(PlannedRotation);
        Assert.Equal(Now, PlannedRotation.Value.ActivatesWhen);
    }

    [Fact]
    public async Task RotateAsync_WhenHandOverNowIsTrue_HandsOverAtTheServersInstant()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, CreateSecret("next"));
        SetupSave();

        var result = await Rotator.RotateAsync(
            CreateRequest(handOverNow: true),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.Rotated, result.Status);
        Assert.NotNull(PlannedRotation);
        Assert.Equal(Now, PlannedRotation.Value.ActivatesWhen);
    }

    [Fact]
    public async Task RotateAsync_WhenHandOverNowAndActivatesWhenAreBothSent_ReturnsInvalidInstants()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();

        var result = await Rotator.RotateAsync(
            CreateRequest(activatesWhen: Now.AddDays(1), handOverNow: true),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.InvalidInstants, result.Status);
        Assert.Equal("Send activatesWhen or handOverNow, not both.", result.Problem);
    }

    [Fact]
    public async Task RotateAsync_WhenTheHandOverIsWithinTheClockSkew_HandsOverNow()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, CreateSecret("next"));
        SetupSave();

        var result = await Rotator.RotateAsync(
            CreateRequest(activatesWhen: Now.AddMinutes(-1)),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.Rotated, result.Status);
        Assert.NotNull(PlannedRotation);
        Assert.Equal(Now, PlannedRotation.Value.ActivatesWhen);
    }

    [Fact]
    public async Task RotateAsync_WhenTheHandOverIsAtTheClockSkewsEdge_HandsOverNow()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, CreateSecret("next"));
        SetupSave();

        var result = await Rotator.RotateAsync(
            CreateRequest(activatesWhen: Now.AddMinutes(-5)),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.Rotated, result.Status);
        Assert.NotNull(PlannedRotation);
        Assert.Equal(Now, PlannedRotation.Value.ActivatesWhen);
    }

    [Fact]
    public async Task RotateAsync_WhenTheHandOverIsJustPastTheClockSkew_ReturnsInvalidInstants()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();

        var result = await Rotator.RotateAsync(
            CreateRequest(activatesWhen: Now.AddMinutes(-5).AddTicks(-1)),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatuses.InvalidInstants, result.Status);
        Assert.Equal("activatesWhen is in the past.", result.Problem);
    }

    [Fact]
    public async Task RotateAsync_WhenTheTenantIsMissing_ReturnsNotFound()
    {
        MockTenantStore
            .Setup(x => x.GetOrDefaultAsync(TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedTenant?)null)
            .Verifiable();

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatuses.NotFound, result.Status);
    }

    [Fact]
    public async Task RotateAsync_WhenAutomaticRolloverIsFalse_GivesTheSuccessorNoManager()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old);
        SetupSave();

        await Rotator.RotateAsync(CreateRequest(automaticRollover: false), CancellationToken.None);

        Assert.NotNull(PlannedRotation);
        Assert.Null(PlannedRotation.Value.ManagedBy);
    }

    #endregion

    #region Helpers

    private static PersistedSecret CreateSecret(
        string secretId,
        string? managedBy = SecretManagers.TenantKeyRollover
    ) =>
        TenantKeyTestData.CreateSecret(
            secretId,
            Now.AddDays(-100),
            Now.AddDays(-30),
            Now.AddDays(60),
            Now.AddDays(67),
            managedBy: managedBy
        );

    private PersistedSecret[] HeldSecrets { get; set; } = [];

    private void SetupTenant(
        string keyCustody = TenantKeyCustody.Held,
        params PersistedSecret[] secrets
    )
    {
        var tenant = new PersistedTenantBuilder
        {
            TenantId = TenantId,
            TeamId = TeamId,
            Issuer = "https://op.example/acme",
            ConcurrencyToken = "token",
            Settings = default,
            SecretsConcurrencyToken = "token",
            Secrets = secrets,
        }.Build();
        tenant.KeyCustody = keyCustody;
        HeldSecrets = secrets;
        MockTenantStore
            .Setup(x => x.GetOrDefaultAsync(TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant)
            .Verifiable();
    }

    private void SetupDescribe(PersistedSecret secret, TenantKeySpecification? specification) =>
        MockPolicy.Setup(x => x.Describe(secret)).Returns(specification).Verifiable();

    private void SetupSettings()
    {
        var teamSettings = CreateStrictMock<IReadOnlySettingCollection>().Object;
        MockEffectiveSettingsResolver
            .Setup(x => x.ResolveTeamAsync(TeamId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(teamSettings)
            .Verifiable();
        MockEffectiveSettingsResolver
            .Setup(x =>
                x.Resolve(teamSettings, OpenIdSettingScopes.Tenant, It.IsAny<JsonElement>())
            )
            .Returns(MockSettings.Object)
            .Verifiable();
    }

    private void SetupPlan(TenantKeyRolloverPlan? plan = null)
    {
        plan ??= new TenantKeyRolloverPlan { Now = Now };
        MockPlanner
            .Setup(x =>
                x.PlanRotation(
                    It.IsAny<TenantKeyRotation>(),
                    It.IsAny<IReadOnlyCollection<PersistedSecret>>(),
                    Now
                )
            )
            .Callback(
                (
                    TenantKeyRotation rotation,
                    IReadOnlyCollection<PersistedSecret> _,
                    DateTimeOffset _
                ) => PlannedRotation = rotation
            )
            .Returns(plan)
            .Verifiable();
    }

    private void SetupApply(params PersistedSecret[] resulting)
    {
        var generated = resulting
            .Where(secret =>
                !HeldSecrets.Any(held =>
                    string.Equals(held.SecretId, secret.SecretId, StringComparison.Ordinal)
                )
            )
            .ToArray();
        MockRollover
            .Setup(x =>
                x.ApplyAsync(
                    MockTenantStore.Object,
                    TenantId,
                    It.IsAny<IReadOnlyCollection<PersistedSecret>>(),
                    It.IsAny<TenantKeyRolloverPlan>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = resulting,
                    AuditEvents = [],
                    RemovedSecrets = [],
                    GeneratedSecrets = generated,
                }
            )
            .Verifiable();
    }

    private void SetupDestroy(params PersistedSecret[] expected) =>
        MockRemoteSecretDestroyer
            .Setup(x =>
                x.DestroyAsync(
                    It.Is<IReadOnlyCollection<PersistedSecret>>(secrets =>
                        secrets.SequenceEqual(expected)
                    )
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupSave(Exception? failure = null)
    {
        var setup = MockStoreManager.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()));
        if (failure is null)
            setup.Returns(ValueTask.CompletedTask).Verifiable();
        else
            setup.ThrowsAsync(failure).Verifiable();
    }

    private static TenantKeyRotationRequest CreateRequest(
        string secretId = "old",
        string? token = null,
        DateTimeOffset? activatesWhen = null,
        DateTimeOffset? retiresWhen = null,
        bool? automaticRollover = null,
        bool handOverNow = false
    ) =>
        new()
        {
            TenantId = TenantId,
            SecretId = secretId,
            ConcurrencyToken = token,
            ActivatesWhen = activatesWhen,
            HandOverNow = handOverNow,
            RetiresWhen = retiresWhen,
            AutomaticRollover = automaticRollover,
        };

    #endregion
}
