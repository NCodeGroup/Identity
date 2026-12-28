// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using Moq;
using NCode.Identity.OpenId.Core.Tests;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants.Keys;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tenants.Keys;

public sealed class DefaultTenantKeyRolloverPlannerTests : BaseTests
{
    private static DateTimeOffset Now { get; } = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static TimeSpan Lifetime { get; } = TimeSpan.FromDays(90);
    private static TimeSpan ActivationDelay { get; } = TimeSpan.FromDays(2);
    private static TimeSpan RetirementGrace { get; } = TimeSpan.FromDays(7);
    private static TimeSpan Interval { get; } = TimeSpan.FromHours(1);

    private OpenIdOptions OpenIdOptions { get; } = new();
    private Mock<ITenantKeyPolicy> MockPolicy { get; }
    private Mock<IReadOnlySettingCollection> MockSettings { get; }
    private DefaultTenantKeyRolloverPlanner Planner { get; }

    // The settings whose token lifetimes the grace covers, declared by the tests rather than taken from the defaults.
    private static string[] TokenLifetimeSettings { get; } =
    ["first_token_lifetime", "second_token_lifetime"];

    public DefaultTenantKeyRolloverPlannerTests()
    {
        OpenIdOptions.Tenant.KeyRollover.Interval = Interval;
        OpenIdOptions.Tenant.KeyRollover.TokenLifetimeSettings = [.. TokenLifetimeSettings];
        MockPolicy = CreateStrictMock<ITenantKeyPolicy>();
        // Leaves the provisioned keys as they are, so a test passes the custody it plans for; the setup is not verified
        // because only Plan reads it. A test that has the policy choose the custody sets it up again.
        MockPolicy
            .Setup(x =>
                x.ForTenant(
                    It.IsAny<IReadOnlyList<TenantKeySpecification>>(),
                    It.IsAny<IReadOnlySettingCollection>()
                )
            )
            .Returns(
                (
                    IReadOnlyList<TenantKeySpecification> specifications,
                    IReadOnlySettingCollection _
                ) => specifications
            );
        // A value-provider stub, loose so a setting a test leaves unset reads as absent; every setup is verified.
        MockSettings = CreateLooseMock<IReadOnlySettingCollection>();
        Planner = new DefaultTenantKeyRolloverPlanner(
            Options.Create(OpenIdOptions),
            MockPolicy.Object
        );
    }

    private static TenantKeySpecification Rs256 => TenantKeyTestData.Rs256;
    private static TenantKeySpecification Es256 => TenantKeyTestData.Es256;
    private static TenantKeySpecification RemoteRs256 => TenantKeyTestData.RemoteRs256;

    #region Plan Tests

    [Fact]
    public void Plan_WhenNoKeyServesAUsedAlgorithm_GeneratesAKeyThatActivatesAtOnce()
    {
        SetupUsed("RS256");
        SetupLifetimes();

        var plan = Planner.Plan([Rs256], [], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(Rs256, generation.Specification);
        Assert.Equal(Now, generation.ActivatesWhen);
        Assert.Equal(Now + Lifetime, generation.RetiresWhen);
        Assert.Equal(Now + Lifetime + RetirementGrace, generation.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.NoActiveKey, generation.Reason);
        Assert.Empty(plan.Activations);
        Assert.Empty(plan.Retirements);
        Assert.Empty(plan.Removals);
    }

    [Fact]
    public void Plan_WhenTheActiveKeyRetiresFarAhead_ChangesNothing()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        SetupSatisfied(Rs256, active);

        var plan = Planner.Plan([Rs256], [active], MockSettings.Object, Now);

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenTheActiveKeyRetiresWithinTheDelayAndTheInterval_GeneratesItsSuccessorForTheHandOver()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var handOver = Now + ActivationDelay + Interval;
        var active = CreateKey("active", activatesWhen: Now.AddDays(-88), retiresWhen: handOver);
        SetupSatisfied(Rs256, active);

        var plan = Planner.Plan([Rs256], [active], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(handOver, generation.ActivatesWhen);
        Assert.Equal(handOver + Lifetime, generation.RetiresWhen);
        Assert.Equal(handOver + Lifetime + RetirementGrace, generation.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.Successor, generation.Reason);
    }

    [Fact]
    public void Plan_WhenTheActiveKeyRetiresJustPastTheHorizon_GeneratesNoSuccessorYet()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-88),
            retiresWhen: Now + ActivationDelay + Interval + TimeSpan.FromSeconds(1)
        );
        SetupSatisfied(Rs256, active);

        var plan = Planner.Plan([Rs256], [active], MockSettings.Object, Now);

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenTheSuccessorIsAlreadyPublished_GeneratesNoSecondSuccessor()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var handOver = Now.AddHours(1);
        var active = CreateKey("active", activatesWhen: Now.AddDays(-90), retiresWhen: handOver);
        var successor = CreateKey(
            "successor",
            activatesWhen: handOver,
            retiresWhen: handOver + Lifetime,
            createdWhen: Now.AddDays(-2)
        );
        SetupSatisfied(Rs256, active, successor);

        var plan = Planner.Plan([Rs256], [active, successor], MockSettings.Object, Now);

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenNoKeyIsActiveAndOneIsPublishedAhead_ActivatesThePublishedKeyAtOnce()
    {
        // The active key was deleted; the successor is published already, so activating it is the least disruptive way
        // to sign again, and no key is generated.
        SetupUsed("RS256");
        SetupLifetimes();
        var later = CreateKey("later", activatesWhen: Now.AddDays(3), retiresWhen: Now.AddDays(93));
        var upcoming = CreateKey(
            "upcoming",
            activatesWhen: Now.AddDays(1),
            retiresWhen: Now.AddDays(91)
        );
        SetupSatisfied(Rs256, later, upcoming);

        var plan = Planner.Plan([Rs256], [later, upcoming], MockSettings.Object, Now);

        var activation = Assert.Single(plan.Activations);
        Assert.Same(upcoming, activation.Secret);
        Assert.Equal(Now, activation.ActivatesWhen);
        Assert.Empty(plan.Generations);
    }

    [Fact]
    public void Plan_WhenTheOnlyKeyIsRetired_GeneratesAKeyThatActivatesAtOnce()
    {
        // A retired key still verifies, so it is kept, and it signs nothing, so it does not serve the algorithm; the
        // policy is strict with no setup, because a key outside its active window is never judged by its material.
        SetupUsed("RS256");
        SetupLifetimes();
        var retired = CreateKey(
            "retired",
            activatesWhen: Now.AddDays(-100),
            retiresWhen: Now.AddDays(-1)
        );

        var plan = Planner.Plan([Rs256], [retired], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(Now, generation.ActivatesWhen);
        Assert.Equal(TenantKeyChangeReasons.NoActiveKey, generation.Reason);
        Assert.Empty(plan.Removals);
    }

    [Fact]
    public void Plan_WhenAManagedKeyHasExpired_RemovesIt()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var expired = CreateKey(
            "expired",
            activatesWhen: Now.AddDays(-200),
            retiresWhen: Now.AddDays(-110),
            expiresWhen: Now
        );
        SetupSatisfied(Rs256, active, expired);

        var plan = Planner.Plan([Rs256], [active, expired], MockSettings.Object, Now);

        var removal = Assert.Single(plan.Removals);
        Assert.Same(expired, removal);
        Assert.Empty(plan.Generations);
    }

    [Fact]
    public void Plan_WhenAnExpiredKeyIsNotTheRollovers_KeepsItForItsCreator()
    {
        // A key an operator generated or imported through the management API has the same origin as a provisioned one;
        // only the manager of its lifecycle tells them apart.
        SetupUsed("RS256");
        SetupLifetimes();
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var expired = CreateKey(
            "expired",
            activatesWhen: Now.AddDays(-200),
            retiresWhen: Now.AddDays(-110),
            expiresWhen: Now,
            managedBy: null
        );
        SetupSatisfied(Rs256, active, expired);

        var plan = Planner.Plan([Rs256], [active, expired], MockSettings.Object, Now);

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenTheSettingsNoLongerUseAnAlgorithm_RetiresItsManagedKeyForTheGrace()
    {
        SetupUsed("ES256");
        SetupLifetimes();
        var unused = CreateKey(
            "unused",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            algorithm: "ES256"
        );
        SetupSatisfied(Es256, active);

        var plan = Planner.Plan([Rs256, Es256], [unused, active], MockSettings.Object, Now);

        var retirement = Assert.Single(plan.Retirements);
        Assert.Same(unused, retirement.Secret);
        Assert.Equal(unused.ActivatesWhen, retirement.ActivatesWhen);
        Assert.Equal(Now, retirement.RetiresWhen);
        Assert.Equal(Now + RetirementGrace, retirement.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.UnusedAlgorithm, retirement.Reason);
        Assert.Empty(plan.Generations);
        Assert.Empty(plan.Extensions);
    }

    [Fact]
    public void Plan_WhenAnUnusedKeyExpiresBeforeTheGraceEnds_ExpiresItAtTheEndOfTheGrace()
    {
        // The grace covers the tokens the key signed until now, whatever expiry the key carried.
        SetupUsed("ES256");
        SetupLifetimes();
        var unused = CreateKey(
            "unused",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(1),
            expiresWhen: Now.AddDays(2)
        );
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            algorithm: "ES256"
        );
        SetupSatisfied(Es256, active);

        var plan = Planner.Plan([Rs256, Es256], [unused, active], MockSettings.Object, Now);

        var retirement = Assert.Single(plan.Retirements);
        Assert.Equal(Now + RetirementGrace, retirement.ExpiresWhen);
        Assert.Empty(plan.Extensions);
    }

    [Fact]
    public void Plan_WhenAnUnusedKeyIsPublishedAhead_RetiresItWithItsActivationAtTheSameInstant()
    {
        // The key never signed, but a client may have encrypted to it, so it stays published for the grace; its active
        // window collapses so its instants stay in order.
        SetupUsed("ES256");
        SetupLifetimes();
        var upcoming = CreateKey(
            "upcoming",
            activatesWhen: Now.AddDays(2),
            retiresWhen: Now.AddDays(92),
            createdWhen: Now.AddHours(-1)
        );
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            algorithm: "ES256"
        );
        SetupSatisfied(Es256, active);

        var plan = Planner.Plan([Rs256, Es256], [upcoming, active], MockSettings.Object, Now);

        var retirement = Assert.Single(plan.Retirements);
        Assert.Same(upcoming, retirement.Secret);
        Assert.Equal(Now, retirement.ActivatesWhen);
        Assert.Equal(Now, retirement.RetiresWhen);
        Assert.Equal(Now + RetirementGrace, retirement.ExpiresWhen);
    }

    [Fact]
    public void Plan_WhenAnUnusedKeyIsAlreadyRetiredOrNotTheRollovers_LeavesIt()
    {
        SetupUsed("ES256");
        SetupLifetimes();
        var retired = CreateKey(
            "retired",
            activatesWhen: Now.AddDays(-100),
            retiresWhen: Now.AddDays(-1)
        );
        var supplied = CreateKey(
            "supplied",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            managedBy: null
        );
        var unbound = CreateKey(
            "unbound",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            algorithm: null
        );
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            algorithm: "ES256"
        );
        SetupSatisfied(Es256, active);

        var plan = Planner.Plan(
            [Rs256, Es256],
            [retired, supplied, unbound, active],
            MockSettings.Object,
            Now
        );

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenTheGraceIsShorterThanTheLongestTokenLifetime_UsesTheLifetimePlusTheClockSkew()
    {
        // No token may outlive the key that verifies it, whatever the configured grace says.
        SetupUsed("RS256");
        SetupLifetimes(
            retirementGrace: TimeSpan.FromHours(1),
            clockSkew: TimeSpan.FromMinutes(5),
            tokenLifetimes: [TimeSpan.FromDays(1), TimeSpan.FromDays(10)]
        );

        var plan = Planner.Plan([Rs256], [], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(
            Now + Lifetime + TimeSpan.FromDays(10) + TimeSpan.FromMinutes(5),
            generation.ExpiresWhen
        );
    }

    [Fact]
    public void Plan_WhenTheLifetimeIsShorterThanTheDelayAndTheInterval_ChainsSuccessorsPastTheHorizon()
    {
        // Each successor signs for one lifetime, so the chain reaches past the horizon in one plan and no pass finds
        // the algorithm without a key: a tenant whose keys sign for a day holds three upcoming keys at a time.
        SetupUsed("RS256");
        var lifetime = TimeSpan.FromDays(1);
        SetupLifetimes(lifetime: lifetime);
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddHours(-23),
            retiresWhen: Now.AddHours(1)
        );
        SetupSatisfied(Rs256, active);

        var plan = Planner.Plan([Rs256], [active], MockSettings.Object, Now);

        Assert.Collection(
            plan.Generations,
            first => Assert.Equal(Now.AddHours(1), first.ActivatesWhen),
            second => Assert.Equal(Now.AddHours(1) + lifetime, second.ActivatesWhen),
            third => Assert.Equal(Now.AddHours(1) + lifetime + lifetime, third.ActivatesWhen)
        );
        Assert.All(
            plan.Generations,
            generation =>
            {
                Assert.Equal(generation.ActivatesWhen + lifetime, generation.RetiresWhen);
                Assert.Equal(TenantKeyChangeReasons.Successor, generation.Reason);
            }
        );
        Assert.True(plan.Generations[^1].RetiresWhen > Now + ActivationDelay + Interval);
    }

    [Fact]
    public void Plan_WhenNoKeyServesAnAlgorithmAndTheLifetimeIsShort_GeneratesTheFirstKeyAndItsSuccessors()
    {
        SetupUsed("RS256");
        SetupLifetimes(lifetime: TimeSpan.FromDays(1));

        var plan = Planner.Plan([Rs256], [], MockSettings.Object, Now);

        Assert.Equal(3, plan.Generations.Count);
        Assert.Equal(TenantKeyChangeReasons.NoActiveKey, plan.Generations[0].Reason);
        Assert.Equal(Now, plan.Generations[0].ActivatesWhen);
        Assert.Equal(TenantKeyChangeReasons.Successor, plan.Generations[1].Reason);
        Assert.Equal(Now.AddDays(1), plan.Generations[1].ActivatesWhen);
    }

    [Fact]
    public void Plan_WhenTheRetirementGraceWasRaisedSinceAKeyWasGenerated_ExtendsItsExpiry()
    {
        // The key was generated under a seven-day grace; an access token that lives thirty days outlives it unless its
        // expiry follows the grace. The upcoming key and the retired key need the same, and a key the rollover did not
        // provision keeps the expiry its creator gave it.
        SetupUsed("RS256");
        SetupLifetimes(tokenLifetimes: [TimeSpan.FromDays(30)]);
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var retired = CreateKey(
            "retired",
            activatesWhen: Now.AddDays(-120),
            retiresWhen: Now.AddDays(-5)
        );
        var supplied = CreateKey(
            "supplied",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            managedBy: null
        );
        SetupSatisfied(Rs256, active, supplied);

        var plan = Planner.Plan([Rs256], [active, retired, supplied], MockSettings.Object, Now);

        Assert.Collection(
            plan.Extensions,
            extension =>
            {
                Assert.Same(active, extension.Secret);
                Assert.Equal(active.RetiresWhen + TimeSpan.FromDays(30), extension.ExpiresWhen);
            },
            extension =>
            {
                Assert.Same(retired, extension.Secret);
                Assert.Equal(retired.RetiresWhen + TimeSpan.FromDays(30), extension.ExpiresWhen);
            }
        );
        Assert.Empty(plan.Generations);
    }

    [Fact]
    public void Plan_WhenTheRetirementGraceWasLoweredSinceAKeyWasGenerated_KeepsItsExpiry()
    {
        // A token issued under the longer grace may still be valid, so an expiry never moves earlier.
        SetupUsed("RS256");
        SetupLifetimes(TimeSpan.FromDays(1));
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            expiresWhen: Now.AddDays(67)
        );
        SetupSatisfied(Rs256, active);

        var plan = Planner.Plan([Rs256], [active], MockSettings.Object, Now);

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenNoKeyIsActiveAndTheGraceWasRaised_ActivatesAndExtendsThePublishedKey()
    {
        // Both changes name the same key; the rollover applies the extension to the key as the activation left it, so
        // the activation is kept.
        SetupUsed("RS256");
        SetupLifetimes(tokenLifetimes: [TimeSpan.FromDays(30)]);
        var upcoming = CreateKey(
            "upcoming",
            activatesWhen: Now.AddDays(1),
            retiresWhen: Now.AddDays(91)
        );
        SetupSatisfied(Rs256, upcoming);

        var plan = Planner.Plan([Rs256], [upcoming], MockSettings.Object, Now);

        var activation = Assert.Single(plan.Activations);
        Assert.Same(upcoming, activation.Secret);
        Assert.Equal(Now, activation.ActivatesWhen);
        var extension = Assert.Single(plan.Extensions);
        Assert.Same(upcoming, extension.Secret);
        Assert.Equal(upcoming.RetiresWhen + TimeSpan.FromDays(30), extension.ExpiresWhen);
        Assert.Empty(plan.Generations);
    }

    [Fact]
    public void Plan_WhenTheOnlyServingKeyIsNotYetActive_ActivatesItAndPlansNoSuccessorFromItsRetirement()
    {
        // The activated key covers the algorithm until it retires, far past the horizon.
        SetupUsed("RS256");
        SetupLifetimes();
        var upcoming = CreateKey(
            "upcoming",
            activatesWhen: Now.AddDays(1),
            retiresWhen: Now.AddDays(91)
        );
        SetupSatisfied(Rs256, upcoming);

        var plan = Planner.Plan([Rs256], [upcoming], MockSettings.Object, Now);

        Assert.Single(plan.Activations);
        Assert.Empty(plan.Generations);
    }

    #endregion

    #region Custody Tests

    [Fact]
    public void Plan_WhenTheTenantChoosesACustody_PlansForTheKeysTheyAreProvisionedWith()
    {
        MockPolicy
            .Setup(x =>
                x.ForTenant(
                    It.Is<IReadOnlyList<TenantKeySpecification>>(specifications =>
                        specifications.SequenceEqual(new[] { Rs256 })
                    ),
                    MockSettings.Object
                )
            )
            .Returns([RemoteRs256])
            .Verifiable();
        SetupUsed("RS256");
        SetupLifetimes();

        var plan = Planner.Plan([Rs256], [], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(RemoteRs256, generation.Specification);
    }

    [Fact]
    public void Plan_WhenTheTenantOptsInWithAnActiveLocalKey_GeneratesTheRemoteKeyAfterTheDelayAndRetiresTheLocalKeyThen()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var local = CreateKey(
            "local",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        SetupSatisfied(RemoteRs256);
        var handOver = Now + ActivationDelay;

        var plan = Planner.Plan([RemoteRs256], [local], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(RemoteRs256, generation.Specification);
        Assert.Equal(handOver, generation.ActivatesWhen);
        Assert.Equal(handOver + Lifetime, generation.RetiresWhen);
        Assert.Equal(handOver + Lifetime + RetirementGrace, generation.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.CustodyChanged, generation.Reason);
        var retirement = Assert.Single(plan.Retirements);
        Assert.Same(local, retirement.Secret);
        Assert.Equal(local.ActivatesWhen, retirement.ActivatesWhen);
        Assert.Equal(handOver, retirement.RetiresWhen);
        Assert.Equal(handOver + RetirementGrace, retirement.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.CustodyChanged, retirement.Reason);
        Assert.Empty(plan.Activations);
        Assert.Empty(plan.Extensions);
        Assert.Empty(plan.Removals);
    }

    [Fact]
    public void Plan_WhenTheLocalKeyRetiresBeforeTheDelayEnds_HandsOverWhenItRetires()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var local = CreateKey(
            "local",
            activatesWhen: Now.AddDays(-89),
            retiresWhen: Now.AddDays(1)
        );
        SetupSatisfied(RemoteRs256);

        var plan = Planner.Plan([RemoteRs256], [local], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(local.RetiresWhen, generation.ActivatesWhen);
        Assert.Equal(local.RetiresWhen + Lifetime, generation.RetiresWhen);
        Assert.Equal(TenantKeyChangeReasons.CustodyChanged, generation.Reason);
        Assert.Empty(plan.Retirements);
        Assert.Empty(plan.Activations);
    }

    [Fact]
    public void Plan_WhenTheTenantOptsInWithAnUpcomingLocalKey_RetiresItAtOnce()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var local = CreateKey(
            "local",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var upcoming = CreateKey(
            "upcoming",
            activatesWhen: Now.AddDays(1),
            retiresWhen: Now.AddDays(91),
            createdWhen: Now.AddHours(-1)
        );
        SetupSatisfied(RemoteRs256);
        var handOver = Now + ActivationDelay;

        var plan = Planner.Plan([RemoteRs256], [local, upcoming], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(handOver, generation.ActivatesWhen);
        Assert.Collection(
            plan.Retirements,
            retirement =>
            {
                Assert.Same(local, retirement.Secret);
                Assert.Equal(handOver, retirement.RetiresWhen);
                Assert.Equal(TenantKeyChangeReasons.CustodyChanged, retirement.Reason);
            },
            retirement =>
            {
                Assert.Same(upcoming, retirement.Secret);
                Assert.Equal(Now, retirement.ActivatesWhen);
                Assert.Equal(Now, retirement.RetiresWhen);
                Assert.Equal(Now + RetirementGrace, retirement.ExpiresWhen);
                Assert.Equal(TenantKeyChangeReasons.CustodyChanged, retirement.Reason);
            }
        );
    }

    [Fact]
    public void Plan_WhenTheHandOverIsPublishedAndNotYetDue_ActivatesAndChangesNothing()
    {
        // The pass after the one that opted in: the remote key is published for the delay, and the local key signs
        // until then, so the remote key is not activated early and the local key is not retired a second time.
        SetupUsed("RS256");
        SetupLifetimes();
        var handOver = Now.AddDays(1);
        var local = CreateKey(
            "local",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: handOver,
            expiresWhen: handOver + RetirementGrace
        );
        var remote = CreateKey(
            "remote",
            activatesWhen: handOver,
            retiresWhen: handOver + Lifetime,
            createdWhen: Now.AddDays(-1)
        );
        SetupSatisfied(RemoteRs256, remote);

        var plan = Planner.Plan([RemoteRs256], [local, remote], MockSettings.Object, Now);

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenTheRemoteKeyIsActive_RetiresTheLocalKeyAtOnce()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var local = CreateKey(
            "local",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var remote = CreateKey(
            "remote",
            activatesWhen: Now.AddDays(-1),
            retiresWhen: Now.AddDays(89)
        );
        SetupSatisfied(RemoteRs256, remote);

        var plan = Planner.Plan([RemoteRs256], [local, remote], MockSettings.Object, Now);

        var retirement = Assert.Single(plan.Retirements);
        Assert.Same(local, retirement.Secret);
        Assert.Equal(local.ActivatesWhen, retirement.ActivatesWhen);
        Assert.Equal(Now, retirement.RetiresWhen);
        Assert.Equal(Now + RetirementGrace, retirement.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.CustodyChanged, retirement.Reason);
        Assert.Empty(plan.Generations);
        Assert.Empty(plan.Activations);
    }

    [Fact]
    public void Plan_WhenNoSupersededKeyIsActive_GeneratesTheKeyActiveAtOnceAndRetiresTheRestAtOnce()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var upcoming = CreateKey(
            "upcoming",
            activatesWhen: Now.AddDays(1),
            retiresWhen: Now.AddDays(91),
            createdWhen: Now.AddHours(-1)
        );
        SetupSatisfied(RemoteRs256);

        var plan = Planner.Plan([RemoteRs256], [upcoming], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(Now, generation.ActivatesWhen);
        Assert.Equal(Now + Lifetime, generation.RetiresWhen);
        Assert.Equal(TenantKeyChangeReasons.NoActiveKey, generation.Reason);
        var retirement = Assert.Single(plan.Retirements);
        Assert.Same(upcoming, retirement.Secret);
        Assert.Equal(Now, retirement.ActivatesWhen);
        Assert.Equal(Now, retirement.RetiresWhen);
        Assert.Equal(Now + RetirementGrace, retirement.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.CustodyChanged, retirement.Reason);
        Assert.Empty(plan.Activations);
    }

    [Fact]
    public void Plan_WhenTheLocalKeyIsAnOperatorsKey_LeavesItAndGeneratesTheKeyActiveAtOnce()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var operatorKey = CreateKey(
            "operator",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            managedBy: null
        );
        SetupSatisfied(RemoteRs256);

        var plan = Planner.Plan([RemoteRs256], [operatorKey], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(Now, generation.ActivatesWhen);
        Assert.Equal(TenantKeyChangeReasons.NoActiveKey, generation.Reason);
        Assert.Empty(plan.Retirements);
        Assert.Empty(plan.Activations);
    }

    [Fact]
    public void Plan_WhenTheTenantOptsOutWithAnActiveRemoteKey_GeneratesTheLocalKeyAfterTheDelayAndRetiresTheRemoteKeyThen()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var remote = CreateKey(
            "remote",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        SetupSatisfied(Rs256);
        var handOver = Now + ActivationDelay;

        var plan = Planner.Plan([Rs256], [remote], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(Rs256, generation.Specification);
        Assert.Equal(handOver, generation.ActivatesWhen);
        Assert.Equal(handOver + Lifetime, generation.RetiresWhen);
        Assert.Equal(TenantKeyChangeReasons.CustodyChanged, generation.Reason);
        var retirement = Assert.Single(plan.Retirements);
        Assert.Same(remote, retirement.Secret);
        Assert.Equal(handOver, retirement.RetiresWhen);
        Assert.Equal(handOver + RetirementGrace, retirement.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.CustodyChanged, retirement.Reason);
    }

    #endregion

    #region HasServingKey Tests

    [Fact]
    public void HasServingKey_WhenAHeldKeyIsActiveOrUpcoming_IsTrue()
    {
        var upcoming = CreateKey(
            "upcoming",
            activatesWhen: Now.AddDays(1),
            retiresWhen: Now.AddDays(91)
        );
        SetupSatisfied(Rs256, upcoming);

        Assert.True(Planner.HasServingKey(Rs256, [upcoming], Now));
    }

    [Fact]
    public void HasServingKey_WhenEveryHeldKeyIsRetiredOrExpired_IsFalse()
    {
        var retired = CreateKey("retired", activatesWhen: Now.AddDays(-100), retiresWhen: Now);
        var expired = CreateKey(
            "expired",
            activatesWhen: Now.AddDays(-200),
            retiresWhen: Now.AddDays(-110),
            expiresWhen: Now.AddDays(-1)
        );

        Assert.False(Planner.HasServingKey(Rs256, [retired, expired], Now));
    }

    [Fact]
    public void HasServingKey_WhenTheActiveKeyDoesNotSatisfyTheSpecification_IsFalse()
    {
        var active = CreateKey(
            "active",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        SetupSatisfied(Es256, active);

        Assert.False(Planner.HasServingKey(Rs256, [active], Now));
    }

    #endregion

    #region Opted-In Key Tests

    [Fact]
    public void Plan_WhenAnOptedInKeyNearsItsRetirement_GeneratesASuccessorLikeIt()
    {
        SetupLifetimes();
        var handOver = Now.AddDays(1);
        var key = CreateKey(
            "opted-in",
            activatesWhen: Now.AddDays(-89),
            retiresWhen: handOver,
            managedBy: SecretManagers.KeyRollover
        );
        SetupDescribe(Rs256, key);

        var plan = Planner.Plan([], [key], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(Rs256, generation.Specification);
        Assert.Equal(handOver, generation.ActivatesWhen);
        Assert.Equal(handOver + Lifetime, generation.RetiresWhen);
        Assert.Equal(handOver + Lifetime + RetirementGrace, generation.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.Successor, generation.Reason);
        Assert.Equal(SecretManagers.KeyRollover, generation.ManagedBy);
    }

    [Fact]
    public void Plan_WhenAnOptedInKeyRetiresPastTheHorizon_GeneratesNothing()
    {
        SetupLifetimes();
        var key = CreateKey(
            "opted-in",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            managedBy: SecretManagers.KeyRollover
        );
        SetupDescribe(Rs256, key);

        var plan = Planner.Plan([], [key], MockSettings.Object, Now);

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenAProvisionedKeyCoversTheOptedInChain_GeneratesNoSecondChain()
    {
        SetupUsed("RS256");
        SetupLifetimes();
        var key = CreateKey(
            "opted-in",
            activatesWhen: Now.AddDays(-89),
            retiresWhen: Now.AddDays(1),
            managedBy: SecretManagers.KeyRollover
        );
        SetupSatisfied(Rs256, key);
        SetupDescribe(Rs256, key);

        var plan = Planner.Plan([Rs256], [key], MockSettings.Object, Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(TenantKeyChangeReasons.Successor, generation.Reason);
        Assert.Equal(SecretManagers.TenantKeyRollover, generation.ManagedBy);
    }

    [Fact]
    public void Plan_WhenTheAlgorithmIsUnused_KeepsTheOptedInKey()
    {
        SetupUsed("ES256");
        SetupLifetimes();
        var key = CreateKey(
            "opted-in",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            managedBy: SecretManagers.KeyRollover
        );
        SetupDescribe(Rs256, key);

        var plan = Planner.Plan([Rs256], [key], MockSettings.Object, Now);

        Assert.Empty(plan.Retirements);
        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void Plan_WhenAnOptedInKeyHasExpired_RemovesIt()
    {
        SetupLifetimes();
        var key = CreateKey(
            "expired",
            activatesWhen: Now.AddDays(-100),
            retiresWhen: Now.AddDays(-10),
            expiresWhen: Now.AddDays(-1),
            managedBy: SecretManagers.KeyRollover
        );

        var plan = Planner.Plan([], [key], MockSettings.Object, Now);

        Assert.Same(key, Assert.Single(plan.Removals));
    }

    [Fact]
    public void Plan_WhenProvisioningIsDisabled_LeavesTheProvisionedKeys()
    {
        OpenIdOptions.Tenant.KeyProvisioning.Enabled = false;
        SetupLifetimes();
        var expiredManaged = CreateKey(
            "expired-managed",
            activatesWhen: Now.AddDays(-100),
            retiresWhen: Now.AddDays(-10),
            expiresWhen: Now.AddDays(-1)
        );
        var shortGrace = CreateKey(
            "short-grace",
            activatesWhen: Now.AddDays(-100),
            retiresWhen: Now.AddDays(-2),
            expiresWhen: Now.AddDays(1)
        );
        var expiredOptedIn = CreateKey(
            "expired-opted-in",
            activatesWhen: Now.AddDays(-100),
            retiresWhen: Now.AddDays(-10),
            expiresWhen: Now.AddDays(-1),
            managedBy: SecretManagers.KeyRollover
        );

        var plan = Planner.Plan(
            [],
            [expiredManaged, shortGrace, expiredOptedIn],
            MockSettings.Object,
            Now
        );

        Assert.Same(expiredOptedIn, Assert.Single(plan.Removals));
        Assert.Empty(plan.Extensions);
    }

    [Fact]
    public void Plan_WhenTheGraceIsRaised_ExtendsTheOptedInKey()
    {
        SetupLifetimes();
        var key = CreateKey(
            "retired",
            activatesWhen: Now.AddDays(-100),
            retiresWhen: Now.AddDays(-2),
            expiresWhen: Now.AddDays(1),
            managedBy: SecretManagers.KeyRollover
        );

        var plan = Planner.Plan([], [key], MockSettings.Object, Now);

        var extension = Assert.Single(plan.Extensions);
        Assert.Same(key, extension.Secret);
        Assert.Equal(Now.AddDays(-2) + RetirementGrace, extension.ExpiresWhen);
    }

    #endregion

    #region PlanRotation Tests

    [Fact]
    public void PlanRotation_WhenTheHandOverIsBeforeTheRetirement_RetiresTheKeyAtTheHandOver()
    {
        var handOver = Now.AddDays(5);
        var key = CreateKey(
            "rotated",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var rotation = CreateRotation(key, handOver, handOver + Lifetime);

        var plan = Planner.PlanRotation(rotation, [key], Now);

        var generation = Assert.Single(plan.Generations);
        Assert.Equal(Rs256, generation.Specification);
        Assert.Equal(handOver, generation.ActivatesWhen);
        Assert.Equal(handOver + Lifetime, generation.RetiresWhen);
        Assert.Equal(handOver + Lifetime + RetirementGrace, generation.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.Rotated, generation.Reason);
        var retirement = Assert.Single(plan.Retirements);
        Assert.Same(key, retirement.Secret);
        Assert.Equal(key.ActivatesWhen, retirement.ActivatesWhen);
        Assert.Equal(handOver, retirement.RetiresWhen);
        Assert.Equal(handOver + RetirementGrace, retirement.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.Rotated, retirement.Reason);
    }

    [Fact]
    public void PlanRotation_WhenTheKeyExpiresBeforeTheGraceEnds_KeepsItsOwnExpiry()
    {
        var handOver = Now.AddDays(5);
        var key = CreateKey(
            "rotated",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60),
            expiresWhen: Now.AddDays(8)
        );
        var rotation = CreateRotation(key, handOver, handOver + Lifetime);
        Assert.True(key.ExpiresWhen < handOver + RetirementGrace);

        var plan = Planner.PlanRotation(rotation, [key], Now);

        var retirement = Assert.Single(plan.Retirements);
        Assert.Equal(key.ExpiresWhen, retirement.ExpiresWhen);
    }

    [Fact]
    public void PlanRotation_WhenTheKeyRetiresBeforeTheHandOver_LeavesItsRetirement()
    {
        var handOver = Now.AddDays(5);
        var key = CreateKey(
            "rotated",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(2)
        );
        var rotation = CreateRotation(key, handOver, handOver + Lifetime);

        var plan = Planner.PlanRotation(rotation, [key], Now);

        Assert.Single(plan.Generations);
        Assert.Empty(plan.Retirements);
    }

    [Fact]
    public void PlanRotation_WhenTheKeyHasAPendingSuccessor_RetiresTheSuccessorAtOnce()
    {
        var handOver = Now.AddDays(5);
        var key = CreateKey(
            "rotated",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var pending = CreateKey(
            "pending",
            activatesWhen: Now.AddDays(3),
            retiresWhen: Now.AddDays(93)
        );
        SetupDescribe(Rs256, pending);
        var rotation = CreateRotation(key, handOver, handOver + Lifetime);

        var plan = Planner.PlanRotation(rotation, [key, pending], Now);

        Assert.Equal(2, plan.Retirements.Count);
        var retirement = Assert.Single(plan.Retirements, r => ReferenceEquals(r.Secret, pending));
        Assert.Equal(Now, retirement.ActivatesWhen);
        Assert.Equal(Now, retirement.RetiresWhen);
        Assert.Equal(Now + RetirementGrace, retirement.ExpiresWhen);
        Assert.Equal(TenantKeyChangeReasons.Rotated, retirement.Reason);
    }

    [Fact]
    public void PlanRotation_GeneratesTheSuccessorWithTheRotationsManager()
    {
        var handOver = Now.AddDays(5);
        var key = CreateKey(
            "rotated",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var rotation = CreateRotation(
            key,
            handOver,
            handOver + Lifetime,
            SecretManagers.KeyRollover
        );

        var plan = Planner.PlanRotation(rotation, [key], Now);

        Assert.Equal(SecretManagers.KeyRollover, Assert.Single(plan.Generations).ManagedBy);
    }

    [Fact]
    public void PlanRotation_WhenTheRotationNamesNoManager_GeneratesTheSuccessorWithNoManager()
    {
        var handOver = Now.AddDays(5);
        var key = CreateKey(
            "rotated",
            activatesWhen: Now.AddDays(-30),
            retiresWhen: Now.AddDays(60)
        );
        var rotation = CreateRotation(key, handOver, handOver + Lifetime, managedBy: null);

        var plan = Planner.PlanRotation(rotation, [key], Now);

        Assert.Null(Assert.Single(plan.Generations).ManagedBy);
    }

    #endregion

    #region Helpers

    private static PersistedSecret CreateKey(
        string secretId,
        DateTimeOffset activatesWhen,
        DateTimeOffset retiresWhen,
        DateTimeOffset? expiresWhen = null,
        DateTimeOffset? createdWhen = null,
        string? algorithm = "RS256",
        string? managedBy = SecretManagers.TenantKeyRollover
    ) =>
        TenantKeyTestData.CreateSecret(
            secretId,
            createdWhen ?? activatesWhen,
            activatesWhen,
            retiresWhen,
            expiresWhen ?? retiresWhen + RetirementGrace,
            algorithm,
            managedBy
        );

    private static TenantKeyRotation CreateRotation(
        PersistedSecret secret,
        DateTimeOffset activatesWhen,
        DateTimeOffset retiresWhen,
        string? managedBy = SecretManagers.TenantKeyRollover
    ) =>
        new()
        {
            Secret = secret,
            Specification = Rs256,
            ActivatesWhen = activatesWhen,
            RetiresWhen = retiresWhen,
            RetirementGrace = RetirementGrace,
            ManagedBy = managedBy,
        };

    // The policy reads a key's specification from its material, which these tests leave to it: a key is described as
    // the specification given and any other key as none.
    private void SetupDescribe(TenantKeySpecification specification, params PersistedSecret[] keys)
    {
        foreach (var key in keys)
        {
            Described[key] = specification;
        }

        if (IsDescribeSetUp)
            return;

        IsDescribeSetUp = true;
        MockPolicy
            .Setup(x => x.Describe(It.IsAny<PersistedSecret>()))
            .Returns(
                (PersistedSecret secret) =>
                    Described.TryGetValue(secret, out var specification) ? specification : null
            )
            .Verifiable();
    }

    private Dictionary<PersistedSecret, TenantKeySpecification> Described { get; } =
        new(ReferenceEqualityComparer.Instance);
    private bool IsDescribeSetUp { get; set; }

    // Every plan reads the first algorithm setting for every specification, so the setup is verified.
    private void SetupUsed(params string[] algorithms)
    {
        object? value = algorithms.ToList();
        MockSettings
            .Setup(x =>
                x.TryGetValue(OpenIdSettingNames.IdTokenSigningAlgValuesSupported, out value)
            )
            .Returns(true)
            .Verifiable();
    }

    // Every plan reads the four lifecycle settings and every token lifetime name once, so each setup is verified; a
    // test calls this once, with the values it overrides.
    private void SetupLifetimes(
        TimeSpan? retirementGrace = null,
        TimeSpan? clockSkew = null,
        TimeSpan[]? tokenLifetimes = null,
        TimeSpan? lifetime = null
    )
    {
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TenantKeyLifetime))
            .Returns(lifetime ?? Lifetime)
            .Verifiable();
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TenantKeyActivationDelay))
            .Returns(ActivationDelay)
            .Verifiable();
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TenantKeyRetirementGrace))
            .Returns(retirementGrace ?? RetirementGrace)
            .Verifiable();
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.ClockSkew))
            .Returns(clockSkew ?? TimeSpan.Zero)
            .Verifiable();

        for (var i = 0; i < (tokenLifetimes?.Length ?? 0); i++)
        {
            object? tokenLifetime = tokenLifetimes![i];
            MockSettings
                .Setup(x => x.TryGetValue(TokenLifetimeSettings[i], out tokenLifetime))
                .Returns(true)
                .Verifiable();
        }
    }

    // The policy judges a key by its material and algorithm, which these tests leave to it: a key satisfies the
    // specification its algorithm names and no other. One strict setup answers every question from that set.
    private void SetupSatisfied(TenantKeySpecification specification, params PersistedSecret[] keys)
    {
        foreach (var key in keys)
        {
            Satisfied.Add((specification, key));
        }

        if (IsPolicySetUp)
            return;

        IsPolicySetUp = true;
        MockPolicy
            .Setup(x =>
                x.IsSatisfiedBy(It.IsAny<TenantKeySpecification>(), It.IsAny<PersistedSecret>())
            )
            .Returns(
                (TenantKeySpecification candidate, PersistedSecret secret) =>
                    Satisfied.Contains((candidate, secret))
            )
            .Verifiable();
    }

    private HashSet<(TenantKeySpecification, PersistedSecret)> Satisfied { get; } = [];
    private bool IsPolicySetUp { get; set; }

    #endregion
}
