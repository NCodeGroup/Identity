// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class DefaultClaimShapingApiTests
{
    #region Set Tests

    [Theory]
    [MemberData(nameof(ReservedTypes))]
    public void Set_ReservedType_ThrowsAndKeepsTheClaims(string claimType)
    {
        var payload = new Dictionary<string, object> { [claimType] = "payload" };
        var subjectClaims = new List<Claim> { new(claimType, "subject") };
        var api = new DefaultClaimShapingApi(payload, subjectClaims);

        var exception = Assert.Throws<ArgumentException>(() => api.Set(claimType, "value"));

        Assert.StartsWith(
            $"The claim type '{claimType}' binds the token and cannot be changed by a claim shaper.",
            exception.Message
        );
        Assert.Equal("payload", payload[claimType]);
        Assert.Equal("subject", Assert.Single(subjectClaims).Value);
    }

    // The server writes no may_act and reads it as the permission for an actor, so a host states it. See ADR-1570.
    [Fact]
    public void Set_MayAct_WritesIt()
    {
        var payload = new Dictionary<string, object>();
        var api = new DefaultClaimShapingApi(payload);
        var mayAct = new Dictionary<string, object> { ["sub"] = "actor" };

        api.Set("may_act", mayAct);

        Assert.Same(mayAct, payload["may_act"]);
    }

    [Fact]
    public void Set_TypeInTheSubjectClaims_MovesItToThePayload()
    {
        var payload = new Dictionary<string, object>();
        var subjectClaims = new List<Claim> { new("department", "old") };
        var api = new DefaultClaimShapingApi(payload, subjectClaims);

        api.Set("department", "new");

        Assert.Empty(subjectClaims);
        Assert.Equal("new", payload["department"]);
    }

    #endregion


    #region Remove Tests

    [Theory]
    [MemberData(nameof(ReservedTypes))]
    public void Remove_ReservedType_ThrowsAndKeepsTheClaims(string claimType)
    {
        var payload = new Dictionary<string, object> { [claimType] = "payload" };
        var subjectClaims = new List<Claim> { new(claimType, "subject") };
        var api = new DefaultClaimShapingApi(payload, subjectClaims);

        Assert.Throws<ArgumentException>(() => api.Remove(claimType));

        Assert.Equal("payload", payload[claimType]);
        Assert.Equal("subject", Assert.Single(subjectClaims).Value);
    }

    [Fact]
    public void Remove_TypeInBoth_RemovesItFromBoth()
    {
        var payload = new Dictionary<string, object> { ["group"] = "a" };
        var subjectClaims = new List<Claim> { new("group", "b") };
        var api = new DefaultClaimShapingApi(payload, subjectClaims);

        var removed = api.Remove("group");

        Assert.True(removed);
        Assert.Empty(payload);
        Assert.Empty(subjectClaims);
        Assert.False(api.TryGetValues("group", out _));
    }

    #endregion


    #region Add Tests

    [Theory]
    [MemberData(nameof(ReservedTypes))]
    public void Add_ReservedType_ThrowsAndAddsNothing(string claimType)
    {
        var payload = new Dictionary<string, object>();
        var api = new DefaultClaimShapingApi(payload);

        Assert.Throws<ArgumentException>(() => api.Add(claimType, "value"));

        Assert.Empty(payload);
    }

    [Fact]
    public void Add_TwiceTheSameType_KeepsBothValues()
    {
        var api = new DefaultClaimShapingApi(new Dictionary<string, object>());

        api.Add("group", "a");
        api.Add("group", "b");

        Assert.True(api.TryGetValues("group", out var values));
        Assert.Equal(["a", "b"], values);
    }

    [Fact]
    public void Add_TypeStoredAsAnArray_AppendsToItsElements()
    {
        var payload = new Dictionary<string, object> { ["group"] = new[] { "a", "b" } };
        var api = new DefaultClaimShapingApi(payload);

        api.Add("group", "c");

        var stored = Assert.IsType<List<object>>(payload["group"]);
        Assert.Equal(["a", "b", "c"], stored);
        Assert.True(api.TryGetValues("group", out var values));
        Assert.Equal(["a", "b", "c"], values);
    }

    [Fact]
    public void Add_TypeHeldOnlyBySubjectClaims_GathersItIntoThePayload()
    {
        var payload = new Dictionary<string, object>();
        var subjectClaims = new List<Claim> { new("group", "b") };
        var api = new DefaultClaimShapingApi(payload, subjectClaims);

        api.Add("group", "c");

        var stored = Assert.IsType<List<object>>(payload["group"]);
        Assert.Equal(["b", "c"], stored);
        Assert.DoesNotContain(subjectClaims, x => x.Type == "group");
        Assert.True(api.TryGetValues("group", out var values));
        Assert.Equal(["b", "c"], values);
    }

    [Fact]
    public void Add_TypeHeldByBoth_KeepsEveryValueOnce()
    {
        var payload = new Dictionary<string, object> { ["group"] = "b" };
        var subjectClaims = new List<Claim> { new("group", "a") };
        var api = new DefaultClaimShapingApi(payload, subjectClaims);

        api.Add("group", "c");

        var stored = Assert.IsType<List<object>>(payload["group"]);
        Assert.Equal(["a", "b", "c"], stored);
        Assert.Empty(subjectClaims);
    }

    #endregion


    #region FlattenNamespaced Tests

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_EachJsonKind_WritesTypedClaims(bool withSubjectClaims)
    {
        var (api, payload) = CreateApi(withSubjectClaims);
        var bag = Parse(
            """{"s":"text","i":42,"d":1.5,"t":true,"f":false,"n":null,"a":[1,2],"o":{"x":1}}"""
        );

        var result = api.FlattenNamespaced(Namespace, bag);

        Assert.True(result);
        Assert.Equal("text", payload[Namespace + "s"]);
        Assert.Equal(42L, payload[Namespace + "i"]);
        Assert.Equal(1.5d, payload[Namespace + "d"]);
        Assert.Equal(true, payload[Namespace + "t"]);
        Assert.Equal(false, payload[Namespace + "f"]);
        Assert.False(payload.ContainsKey(Namespace + "n"));
        Assert.Equal(
            JsonValueKind.Array,
            Assert.IsType<JsonElement>(payload[Namespace + "a"]).ValueKind
        );
        Assert.Equal(
            JsonValueKind.Object,
            Assert.IsType<JsonElement>(payload[Namespace + "o"]).ValueKind
        );
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_HttpNamespace_Throws(bool withSubjectClaims)
    {
        var (api, _) = CreateApi(withSubjectClaims);

        Assert.Throws<ArgumentException>(() =>
            api.FlattenNamespaced("http://claims.example.com/", Parse("{}"))
        );
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_NamespaceWithoutTrailingSlash_Throws(bool withSubjectClaims)
    {
        var (api, _) = CreateApi(withSubjectClaims);

        Assert.Throws<ArgumentException>(() =>
            api.FlattenNamespaced("https://claims.example.com", Parse("{}"))
        );
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_BagOverTheBound_AddsNothing(bool withSubjectClaims)
    {
        var (api, payload) = CreateApi(withSubjectClaims);
        var tooManyKeys = Parse(
            "{" + string.Join(",", Enumerable.Range(0, 33).Select(i => $"\"k{i}\":1")) + "}"
        );
        var tooLong = Parse("{\"k\":\"" + new string('x', 4100) + "\"}");
        var notAnObject = Parse("[1]");

        Assert.False(api.FlattenNamespaced(Namespace, tooManyKeys));
        Assert.False(api.FlattenNamespaced(Namespace, tooLong));
        Assert.False(api.FlattenNamespaced(Namespace, notAnObject));
        Assert.Empty(payload);
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_NumberOutOfRange_AddsNothing(bool withSubjectClaims)
    {
        var (api, payload) = CreateApi(withSubjectClaims);
        var bag = Parse("""{"a":"x","n":1e400}""");

        Assert.False(api.FlattenNamespaced(Namespace, bag));
        Assert.Empty(payload);
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_BagAtTheKeyLimit_AddsEveryKey(bool withSubjectClaims)
    {
        var (api, payload) = CreateApi(withSubjectClaims);
        var bag = Parse(
            "{" + string.Join(",", Enumerable.Range(0, 32).Select(i => $"\"k{i}\":1")) + "}"
        );

        Assert.True(api.FlattenNamespaced(Namespace, bag));
        Assert.Equal(32, payload.Count);
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_BagAtTheByteLimit_AddsIt(bool withSubjectClaims)
    {
        var (api, payload) = CreateApi(withSubjectClaims);
        var json = "{\"k\":\"" + new string('x', 4096 - 8) + "\"}";
        Assert.Equal(4096, json.Length);

        Assert.True(api.FlattenNamespaced(Namespace, Parse(json)));
        Assert.Single(payload);
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_KeyAtTheLengthLimit_AddsIt(bool withSubjectClaims)
    {
        var (api, payload) = CreateApi(withSubjectClaims);
        var key = new string('k', 64);

        Assert.True(api.FlattenNamespaced(Namespace, Parse("{\"" + key + "\":1}")));
        Assert.True(payload.ContainsKey(Namespace + key));
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_KeyOutsideTheRule_AddsNothing(bool withSubjectClaims)
    {
        var (api, payload) = CreateApi(withSubjectClaims);
        var longKey = new string('k', 65);

        Assert.False(api.FlattenNamespaced(Namespace, Parse("""{"good":1,"bad key":2}""")));
        Assert.False(api.FlattenNamespaced(Namespace, Parse("""{"good":1,"":2}""")));
        Assert.False(api.FlattenNamespaced(Namespace, Parse("{\"good\":1,\"" + longKey + "\":2}")));
        Assert.Empty(payload);
    }

    [Theory]
    [MemberData(nameof(WithSubjectClaims))]
    public void FlattenNamespaced_ProfileBagWithRoleAndEmailVerified_AddsNoTopLevelClaim(
        bool withSubjectClaims
    )
    {
        var (api, payload) = CreateApi(withSubjectClaims);

        var result = api.FlattenNamespaced(
            Namespace,
            Parse("""{"role":"admin","email_verified":true}""")
        );

        Assert.True(result);
        Assert.False(payload.ContainsKey("role"));
        Assert.False(payload.ContainsKey("email_verified"));
        Assert.Equal("admin", payload[Namespace + "role"]);
        Assert.Equal(true, payload[Namespace + "email_verified"]);
    }

    #endregion


    #region Scaffolding

    private const string Namespace = "https://claims.example.com/";

    public static TheoryData<bool> WithSubjectClaims => new() { true, false };

    public static TheoryData<string> ReservedTypes => new(ClaimShapingReservedClaimTypes.All);

    private static (DefaultClaimShapingApi Api, Dictionary<string, object> Payload) CreateApi(
        bool withSubjectClaims
    )
    {
        var payload = new Dictionary<string, object>();
        return (
            new DefaultClaimShapingApi(payload, withSubjectClaims ? new List<Claim>() : null),
            payload
        );
    }

    private static JsonElement Parse(string json) => JsonElement.Parse(json);

    #endregion
}
