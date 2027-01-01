// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingApiFactoryTests
{
    #region Create Tests

    [Fact]
    public void Create_SetOfASubjectClaimType_ChangesTheClaimsInPlace()
    {
        var payload = new Dictionary<string, object>();
        var subjectClaims = new List<Claim> { new("department", "old") };
        var api = ClaimShapingApiFactory.Create(payload, subjectClaims);

        api.Set("department", "new");

        Assert.Equal("new", payload["department"]);
        Assert.Empty(subjectClaims);
    }

    [Fact]
    public void Create_SetOfAReservedType_Throws()
    {
        var api = ClaimShapingApiFactory.Create(new Dictionary<string, object>());

        Assert.Throws<ArgumentException>(() => api.Set("sub", "value"));
    }

    [Fact]
    public void Create_NullPayloadClaims_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => ClaimShapingApiFactory.Create(null!));
    }

    #endregion
}
