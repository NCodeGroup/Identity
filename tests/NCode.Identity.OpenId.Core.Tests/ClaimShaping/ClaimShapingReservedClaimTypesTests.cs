// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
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

    #endregion
}
