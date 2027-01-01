// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class DefaultClaimShaperCatalogTests
{
    #region Scaffolding

    private sealed class NoOpShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private static ClaimShaperRegistration Register(
        string name,
        string[]? before = null,
        string[]? after = null,
        params string[] stages
    ) =>
        new()
        {
            Name = name,
            Stages = stages.Length == 0 ? [ClaimShapingStages.AccessToken] : [.. stages],
            Before = [.. before ?? []],
            After = [.. after ?? []],
            ShaperType = typeof(NoOpShaper),
        };

    private static ClaimShaperRegistration RegisterRequired(string name) =>
        new()
        {
            Name = name,
            Stages = [ClaimShapingStages.AccessToken],
            IsRequired = true,
            ShaperType = typeof(NoOpShaper),
        };

    private static string[] Names(IEnumerable<ClaimShaperRegistration> registrations) =>
        registrations.Select(registration => registration.Name).ToArray();

    #endregion

    #region GetOrder Tests

    [Fact]
    public void GetOrder_Relations_PlaceTheShapers()
    {
        var catalog = new DefaultClaimShaperCatalog([
            Register("badge", after: ["tier"]),
            Register("audit"),
            Register("tier", before: ["audit"]),
        ]);

        Assert.Equal(
            ["tier", "badge", "audit"],
            Names(catalog.GetOrder(ClaimShapingStages.AccessToken))
        );
    }

    [Fact]
    public void GetOrder_StageWithoutShapers_IsEmpty()
    {
        var catalog = new DefaultClaimShaperCatalog([Register("tier")]);

        Assert.Empty(catalog.GetOrder(ClaimShapingStages.UserInfo));
    }

    [Fact]
    public void GetOrder_RelationThroughAShaperOfAnotherStage_HoldsAtEachStage()
    {
        var catalog = new DefaultClaimShaperCatalog([
            Register("last", after: ["middle"], stages: [ClaimShapingStages.AccessToken]),
            Register("middle", after: ["first"], stages: [ClaimShapingStages.IdToken]),
            Register("first", stages: [ClaimShapingStages.AccessToken]),
        ]);

        Assert.Equal(["first", "last"], Names(catalog.GetOrder(ClaimShapingStages.AccessToken)));
        Assert.Equal(["middle"], Names(catalog.GetOrder(ClaimShapingStages.IdToken)));
    }

    [Fact]
    public void GetOrder_SameRegistrations_SameOrderEveryTime()
    {
        ClaimShaperRegistration[] registrations =
        [
            Register("c"),
            Register("a", after: ["c"]),
            Register("b"),
            Register("d", before: ["b"]),
        ];

        var first = Names(
            new DefaultClaimShaperCatalog(registrations).GetOrder(ClaimShapingStages.AccessToken)
        );
        var second = Names(
            new DefaultClaimShaperCatalog(registrations).GetOrder(ClaimShapingStages.AccessToken)
        );

        Assert.Equal(["c", "a", "d", "b"], first);
        Assert.Equal(first, second);
    }

    #endregion

    #region GetApplying Tests

    [Fact]
    public void GetApplying_SelectionUnset_AppliesEveryShaper()
    {
        var catalog = new DefaultClaimShaperCatalog([Register("a"), Register("b"), Register("c")]);

        var applying = catalog.GetApplying(ClaimShapingStages.AccessToken, null);

        Assert.Equal(["a", "b", "c"], Names(applying));
    }

    [Fact]
    public void GetApplying_IntersectedSelection_AppliesOnlyTheShapersItNames()
    {
        var catalog = new DefaultClaimShaperCatalog([Register("a"), Register("b"), Register("c")]);
        string[] platform = ["a", "b", "c"];
        string[] tenant = ["a", "b"];
        string[] client = ["b", "c"];
        var effective = platform.Intersect(tenant).Intersect(client).ToArray();

        var applying = catalog.GetApplying(ClaimShapingStages.AccessToken, effective);

        Assert.Equal(["b"], Names(applying));
    }

    [Fact]
    public void GetApplying_RequiredShaperLeftOut_AppliesIt()
    {
        var catalog = new DefaultClaimShaperCatalog([Register("a"), RegisterRequired("b")]);

        var applying = catalog.GetApplying(ClaimShapingStages.AccessToken, ["a"]);

        Assert.Equal(["a", "b"], Names(applying));
    }

    [Fact]
    public void GetApplying_ClientSelectionWiderThanTheTenants_AppliesOnlyTheTenantsShapers()
    {
        var catalog = new DefaultClaimShaperCatalog([Register("a"), Register("b")]);
        string[] tenant = ["a"];
        string[] client = ["a", "b"];
        var effective = tenant.Intersect(client).ToArray();

        var applying = catalog.GetApplying(ClaimShapingStages.AccessToken, effective);

        Assert.Equal(["a"], Names(applying));
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_BlankName_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultClaimShaperCatalog([Register(" ")])
        );

        Assert.Equal("A claim shaper is registered without a name.", exception.Message);
    }

    [Fact]
    public void Constructor_DuplicateName_ThrowsNamingIt()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultClaimShaperCatalog([Register("tier"), Register("tier")])
        );

        Assert.Equal("The claim shaper 'tier' is registered twice.", exception.Message);
    }

    [Fact]
    public void Constructor_DanglingRelation_ThrowsNamingBoth()
    {
        var before = Assert.Throws<InvalidOperationException>(() =>
            new DefaultClaimShaperCatalog([Register("tier", before: ["missing"])])
        );
        var after = Assert.Throws<InvalidOperationException>(() =>
            new DefaultClaimShaperCatalog([Register("tier", after: ["missing"])])
        );

        Assert.Equal(
            "The claim shaper 'tier' runs before 'missing', which is not registered.",
            before.Message
        );
        Assert.Equal(
            "The claim shaper 'tier' runs after 'missing', which is not registered.",
            after.Message
        );
    }

    [Fact]
    public void Constructor_Cycle_ThrowsNamingTheCycle()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultClaimShaperCatalog([
                Register("free"),
                Register("a", before: ["b"]),
                Register("b", before: ["c"]),
                Register("c", before: ["a"]),
            ])
        );

        Assert.Equal("The claim shapers 'a', 'b', 'c' form a cycle.", exception.Message);
    }

    #endregion
}
