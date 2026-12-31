// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingSelectionTests
{
    private const string Stage = ClaimShapingStages.AccessToken;

    private sealed class Shaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private static ClaimShaperRegistration Register(string name, bool isRequired = false) =>
        new()
        {
            Name = name,
            Stages = [Stage],
            IsRequired = isRequired,
            ShaperType = typeof(Shaper),
        };

    private static ClaimShaperCatalog CreateCatalog(
        params ClaimShaperRegistration[] registrations
    ) => new(registrations);

    private static string[] Names(IReadOnlyList<ClaimShaperRegistration> registrations) =>
        [.. registrations.Select(registration => registration.Name)];

    [Fact]
    public void Selection_Unset_AppliesEveryShaper()
    {
        var catalog = CreateCatalog(Register("a"), Register("b"), Register("c"));

        var applying = catalog.GetApplying(Stage, null);

        Assert.Equal(["a", "b", "c"], Names(applying));
    }

    [Fact]
    public void Selection_TenantAndClient_MergeByIntersection()
    {
        var catalog = CreateCatalog(Register("a"), Register("b"), Register("c"));
        string[] platform = ["a", "b", "c"];
        string[] tenant = ["a", "b"];
        string[] client = ["b", "c"];
        var effective = platform.Intersect(tenant).Intersect(client).ToArray();

        var applying = catalog.GetApplying(Stage, effective);

        Assert.Equal(["b"], Names(applying));
    }

    [Fact]
    public void Selection_RequiredShaper_AppliesWhenLeftOut()
    {
        var catalog = CreateCatalog(Register("a"), Register("b", isRequired: true));

        var applying = catalog.GetApplying(Stage, ["a"]);

        Assert.Equal(["a", "b"], Names(applying));
    }

    [Fact]
    public void Selection_ClientNeverAddsBackWhatTheTenantLeftOut()
    {
        var catalog = CreateCatalog(Register("a"), Register("b"));
        string[] tenant = ["a"];
        string[] client = ["a", "b"];
        var effective = tenant.Intersect(client).ToArray();

        var applying = catalog.GetApplying(Stage, effective);

        Assert.Equal(["a"], Names(applying));
    }
}
