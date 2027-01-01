// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingReservedClaimTypesTests
{
    #region All Tests

    [Fact]
    public void All_ListsEachClaimTypeThatBindsAToken()
    {
        string[] expected =
        [
            "iss",
            "sub",
            "aud",
            "exp",
            "nbf",
            "iat",
            "jti",
            "client_id",
            "cnf",
            "sid",
            "scope",
            "tid",
            "auth_time",
            "acr",
            "amr",
            "nonce",
            "azp",
            "at_hash",
            "c_hash",
            "s_hash",
            "act",
            "idp",
            "urn:ncode:identity:connection",
            "urn:ncode:identity:presented",
        ];

        var actual = ClaimShapingReservedClaimTypes.All;

        Assert.Equal(expected.Order(), actual.Order());
    }

    // A claim type no shaper can change is one the server states, so no connection's mapping can produce it either.
    [Fact]
    public void All_WithTheBuiltInDataSource_HoldsOnlyClaimTypesTheServerOwns()
    {
        var serverOwned = new DefaultServerOwnedClaimTypeDataSource().Collection.Select(claimType =>
            claimType.Name
        );

        var unowned = ClaimShapingReservedClaimTypes.All.Except(
            serverOwned,
            StringComparer.Ordinal
        );

        Assert.Empty(unowned);
    }

    #endregion
}
