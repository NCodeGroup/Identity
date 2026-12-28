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
            .Returns(TimeSpan.FromDays(90));
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TenantKeyActivationDelay))
            .Returns(TimeSpan.FromDays(2));
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TenantKeyRetirementGrace))
            .Returns(TimeSpan.FromDays(7));
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.ClockSkew))
            .Returns(TimeSpan.FromMinutes(5));

        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<ITenantStore>())
            .Returns(MockTenantStore.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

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

    private void SetupApply(params PersistedSecret[] resulting) =>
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
                }
            )
            .Verifiable();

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
        bool? automaticRollover = null
    ) =>
        new()
        {
            TenantId = TenantId,
            SecretId = secretId,
            ConcurrencyToken = token,
            ActivatesWhen = activatesWhen,
            RetiresWhen = retiresWhen,
            AutomaticRollover = automaticRollover,
        };

    [Fact]
    public async Task RotateAsync_WhenTheKeyIsRotatable_AppliesTheRotationAndSaves()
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

        Assert.Equal(TenantKeyRotationStatus.Rotated, result.Status);
        Assert.Equal(successor, result.Successor);
        Assert.Equal(old, result.Rotated);
        Assert.Null(result.Problem);
        Assert.NotNull(PlannedRotation);
        Assert.Equal(old, PlannedRotation.Value.Secret);
    }

    [Fact]
    public async Task RotateAsync_WhenTheSecretIsMissing_ReturnsNotFound()
    {
        SetupTenant(secrets: [CreateSecret("other")]);

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatus.NotFound, result.Status);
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

        Assert.Equal(TenantKeyRotationStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task RotateAsync_WhenTheCustodyIsFenced_ReturnsFenced()
    {
        SetupTenant(TenantKeyCustody.Outgoing, CreateSecret("old"));

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatus.Fenced, result.Status);
    }

    [Fact]
    public async Task RotateAsync_WhenTheKeyCannotBeDescribed_ReturnsNotRotatable()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, null);

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatus.NotRotatable, result.Status);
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
            CreateRequest(activatesWhen: Now.AddMinutes(-1)),
            CancellationToken.None
        );

        Assert.Equal(TenantKeyRotationStatus.InvalidInstants, result.Status);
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
    public async Task RotateAsync_WhenTheSaveLosesTheRace_ReturnsConflict()
    {
        var old = CreateSecret("old");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old);
        SetupSave(new StoreConcurrencyException());
        SetupDestroy();

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task RotateAsync_WhenTheSaveLosesTheRace_DestroysTheSuccessor()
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

        var result = await Rotator.RotateAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(TenantKeyRotationStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task RotateAsync_WhenTheSaveFails_DestroysTheSuccessorAndThrows()
    {
        var old = CreateSecret("old");
        var successor = CreateSecret("next");
        SetupTenant(secrets: [old]);
        SetupDescribe(old, TenantKeyTestData.Rs256);
        SetupSettings();
        SetupPlan();
        SetupApply(old, successor);
        SetupSave(new InvalidOperationException("save failed"));
        SetupDestroy(successor);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Rotator.RotateAsync(CreateRequest(), CancellationToken.None)
        );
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

        Assert.Equal(TenantKeyRotationStatus.Rotated, result.Status);
        Assert.Equal(successor, result.Successor);
        Assert.Equal([pending], result.Retired);
    }
}
