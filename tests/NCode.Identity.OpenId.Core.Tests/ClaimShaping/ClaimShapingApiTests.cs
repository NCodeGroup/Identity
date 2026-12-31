// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingApiTests
{
    [Theory]
    [InlineData("sub")]
    [InlineData("aud")]
    [InlineData("acr")]
    public void Set_ReservedType_Throws(string claimType)
    {
        var api = new ClaimShapingApi(new Dictionary<string, object>());

        var exception = Assert.Throws<ArgumentException>(() => api.Set(claimType, "value"));

        Assert.StartsWith(
            $"The claim type '{claimType}' binds the token and cannot be changed by a claim shaper.",
            exception.Message
        );
    }

    [Fact]
    public void Remove_ReservedType_Throws()
    {
        var api = new ClaimShapingApi(new Dictionary<string, object> { ["sub"] = "user" });

        Assert.Throws<ArgumentException>(() => api.Remove("sub"));
    }

    [Fact]
    public void Set_TypeInTheSubjectClaims_MovesItToThePayload()
    {
        var payload = new Dictionary<string, object>();
        var subjectClaims = new List<Claim> { new("department", "old") };
        var api = new ClaimShapingApi(payload, subjectClaims);

        api.Set("department", "new");

        Assert.Empty(subjectClaims);
        Assert.Equal("new", payload["department"]);
    }

    [Fact]
    public void Add_TwiceTheSameType_KeepsBothValues()
    {
        var api = new ClaimShapingApi(new Dictionary<string, object>());

        api.Add("group", "a");
        api.Add("group", "b");

        Assert.True(api.TryGetValues("group", out var values));
        Assert.Equal(["a", "b"], values);
    }

    [Fact]
    public void Remove_TypeInBoth_RemovesItFromBoth()
    {
        var payload = new Dictionary<string, object> { ["group"] = "a" };
        var subjectClaims = new List<Claim> { new("group", "b") };
        var api = new ClaimShapingApi(payload, subjectClaims);

        var removed = api.Remove("group");

        Assert.True(removed);
        Assert.Empty(payload);
        Assert.Empty(subjectClaims);
        Assert.False(api.TryGetValues("group", out _));
    }
}
