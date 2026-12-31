// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShaperCatalogTests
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
            Stages = stages.Length == 0 ? [ClaimShapingStages.AccessToken] : stages,
            Before = before ?? [],
            After = after ?? [],
            ShaperType = typeof(NoOpShaper),
        };

    private static string[] Names(IEnumerable<ClaimShaperRegistration> registrations) =>
        registrations.Select(registration => registration.Name).ToArray();

    #endregion

    #region GetOrder Tests

    [Fact]
    public void GetOrder_Relations_PlaceTheShapers()
    {
        var catalog = new ClaimShaperCatalog([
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
        var catalog = new ClaimShaperCatalog([Register("tier")]);

        Assert.Empty(catalog.GetOrder(ClaimShapingStages.UserInfo));
    }

    [Fact]
    public void GetOrder_RelationThroughAShaperOfAnotherStage_HoldsAtEachStage()
    {
        var catalog = new ClaimShaperCatalog([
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
            new ClaimShaperCatalog(registrations).GetOrder(ClaimShapingStages.AccessToken)
        );
        var second = Names(
            new ClaimShaperCatalog(registrations).GetOrder(ClaimShapingStages.AccessToken)
        );

        Assert.Equal(["c", "a", "d", "b"], first);
        Assert.Equal(first, second);
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_DuplicateName_ThrowsNamingIt()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ClaimShaperCatalog([Register("tier"), Register("tier")])
        );

        Assert.Equal("The claim shaper 'tier' is registered twice.", exception.Message);
    }

    [Fact]
    public void Constructor_DanglingRelation_ThrowsNamingBoth()
    {
        var before = Assert.Throws<InvalidOperationException>(() =>
            new ClaimShaperCatalog([Register("tier", before: ["missing"])])
        );
        var after = Assert.Throws<InvalidOperationException>(() =>
            new ClaimShaperCatalog([Register("tier", after: ["missing"])])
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
            new ClaimShaperCatalog([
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
