// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class UpstreamIdentityTests
{
    private static UpstreamIdentity CreateIdentity(
        Dictionary<string, ImmutableArray<string>> defaultClaims
    ) =>
        new()
        {
            Subject = "subject-1",
            Issuer = null,
            Claims = [],
            ClaimMapping = new ConnectionClaimMapping(),
            DefaultClaims = defaultClaims,
        };

    #region DefaultClaims Property Tests

    [Fact]
    public void DefaultClaims_WhenTheGivenDictionaryChanges_StayAsTheyWere()
    {
        var defaultClaims = new Dictionary<string, ImmutableArray<string>> { ["name"] = ["name"] };
        var upstreamIdentity = CreateIdentity(defaultClaims);

        defaultClaims["department"] = ["department"];

        Assert.Equal(["name"], upstreamIdentity.DefaultClaims.Keys);
    }

    [Fact]
    public void DefaultClaims_WhenClaimTypesDifferOnlyInCase_KeepEachInItsPlace()
    {
        var upstreamIdentity = CreateIdentity(
            new Dictionary<string, ImmutableArray<string>>
            {
                ["zoneinfo"] = ["zoneinfo"],
                ["Email"] = ["upn"],
                ["department"] = ["department"],
                ["email"] = ["email"],
            }
        );

        Assert.Equal(
            ["zoneinfo", "Email", "department", "email"],
            upstreamIdentity.DefaultClaims.Keys
        );
    }

    #endregion
}
