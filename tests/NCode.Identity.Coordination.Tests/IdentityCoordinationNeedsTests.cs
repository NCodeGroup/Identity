// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using NCode.Coordination;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public class IdentityCoordinationNeedsTests
{
    private static IEnumerable<FeatureRequirement> DeclaredNeeds() =>
        typeof(IdentityCoordinationNeeds)
            .GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(property => property.PropertyType == typeof(FeatureRequirement))
            .OrderBy(property => property.MetadataToken)
            .Select(property => (FeatureRequirement)property.GetValue(null)!);

    #region All Property Tests

    [Fact]
    public void All_WhenRead_ListsEveryDeclaredNeedInDeclarationOrder()
    {
        var declared = DeclaredNeeds().ToList();

        var all = IdentityCoordinationNeeds.All;

        Assert.Equal(declared, all);
    }

    [Fact]
    public void All_WhenRead_NamesEachFeatureOnce()
    {
        var features = IdentityCoordinationNeeds.All.Select(need => need.Feature).ToList();

        Assert.Equal(features.Count, features.Distinct(StringComparer.Ordinal).Count());
    }

    #endregion

    #region RedirectSignIn Property Tests

    [Fact]
    public void RedirectSignIn_WhenRead_IsALinearizableRecord()
    {
        var need = IdentityCoordinationNeeds.RedirectSignIn;

        Assert.Equal("identity.redirect-sign-in", need.Feature);
        Assert.Equal(Primitives.Record, need.Primitive);
        Assert.Equal(2, need.Guarantees.Length);
        Assert.Contains(Guarantees.LinearizableUntilFailover, need.Guarantees);
        Assert.Contains(Guarantees.ServerClock, need.Guarantees);
        Assert.Null(need.Keyspace);
    }

    #endregion
}
