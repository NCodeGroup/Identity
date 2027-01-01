// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class ConnectionClaimMappingTests
{
    #region Claims Property Tests

    [Fact]
    public void Claims_WhenTheGivenDictionaryChanges_StayAsTheyWere()
    {
        var claims = new Dictionary<string, ImmutableArray<string>> { ["name"] = ["name"] };
        var mapping = new ConnectionClaimMapping { Claims = claims };

        claims["department"] = ["department"];

        Assert.NotNull(mapping.Claims);
        Assert.Equal(["name"], mapping.Claims.Keys);
    }

    #endregion

    #region Deserialize Tests

    [Fact]
    public void Deserialize_WhenTheDocumentIsEmpty_TrustsNothing()
    {
        var mapping = JsonSerializer.Deserialize<ConnectionClaimMapping>("{}");

        Assert.NotNull(mapping);
        Assert.Null(mapping.Claims);
        Assert.Empty(mapping.TrustedEmailDomains);
        Assert.False(mapping.TrustUnmarkedEmail);
        Assert.False(mapping.TrustAuthenticationMethods);
    }

    [Fact]
    public void Deserialize_WhenTheClaimsAreAnEmptyObject_MapsNoClaim()
    {
        var mapping = JsonSerializer.Deserialize<ConnectionClaimMapping>("""{"claims":{}}""");

        Assert.NotNull(mapping);
        Assert.NotNull(mapping.Claims);
        Assert.Empty(mapping.Claims);
    }

    #endregion

    #region Serialize Tests

    [Fact]
    public void Serialize_WhenTheDocumentIsRead_RoundTripsEveryMember()
    {
        const string document =
            """{"claims":{"name":["name","cn"]},"trusted_email_domains":["partner.example"],"trust_unmarked_email":true,"trust_authentication_methods":true,"other":1}""";

        var mapping = JsonSerializer.Deserialize<ConnectionClaimMapping>(document);

        Assert.NotNull(mapping);
        Assert.NotNull(mapping.Claims);
        Assert.Equal<string>(["name", "cn"], mapping.Claims["name"]);
        Assert.Equal<string>(["partner.example"], mapping.TrustedEmailDomains);
        Assert.True(mapping.TrustUnmarkedEmail);
        Assert.True(mapping.TrustAuthenticationMethods);
        Assert.Equal(document, JsonSerializer.Serialize(mapping));
    }

    [Fact]
    public void Serialize_WhenClaimTypesDifferOnlyInCase_KeepsEachInItsPlace()
    {
        const string document =
            """{"claims":{"zoneinfo":["zoneinfo"],"Email":["upn"],"department":["department"],"email":["email"]},"trusted_email_domains":[],"trust_unmarked_email":false,"trust_authentication_methods":false}""";

        var mapping = JsonSerializer.Deserialize<ConnectionClaimMapping>(document);

        Assert.Equal(document, JsonSerializer.Serialize(mapping));
    }

    #endregion
}
