// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Claims;
using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class DefaultConnectionClaimMapperTests
{
    private const string Address = "user@partner.example";

    private static Dictionary<string, ImmutableArray<string>> MapsEmail { get; } =
        new() { ["email"] = ["email"] };

    private static MappedUpstreamClaims Map(
        ConnectionClaimMapping claimMapping,
        params Claim[] claims
    )
    {
        var upstreamIdentity = new UpstreamIdentity
        {
            Subject = "subject-1",
            Issuer = null,
            Claims = [.. claims],
            ClaimMapping = claimMapping,
            DefaultClaims = new Dictionary<string, ImmutableArray<string>>
            {
                ["name"] = ["name"],
                ["email"] = ["email"],
            },
        };
        return new DefaultConnectionClaimMapper().Map(upstreamIdentity);
    }

    private static ConnectionClaimMapping TrustsPartner(bool trustUnmarkedEmail = false) =>
        new()
        {
            Claims = MapsEmail,
            TrustedEmailDomains = ["partner.example"],
            TrustUnmarkedEmail = trustUnmarkedEmail,
        };

    private static List<(string Type, string Value)> ToPairs(MappedUpstreamClaims mapped) =>
        mapped.Claims.Select(claim => (claim.Type, claim.Value)).ToList();

    #region Map Tests

    [Fact]
    public void Map_WhenTheMappingListsClaims_CopiesOnlyThose()
    {
        var mapping = new ConnectionClaimMapping
        {
            Claims = new Dictionary<string, ImmutableArray<string>>
            {
                ["department"] = ["https://claims.partner.example/department"],
            },
        };

        var mapped = Map(
            mapping,
            new Claim("https://claims.partner.example/department", "sales"),
            new Claim("name", "User"),
            new Claim("is_admin", "true")
        );

        Assert.Equal([("department", "sales")], ToPairs(mapped));
    }

    [Fact]
    public void Map_WhenSeveralSourcesAreAsserted_ReadsEveryValueFromTheFirst()
    {
        var mapping = new ConnectionClaimMapping
        {
            Claims = new Dictionary<string, ImmutableArray<string>>
            {
                ["group"] = ["missing", "groups", "roles"],
            },
        };

        var mapped = Map(
            mapping,
            new Claim("roles", "role-1"),
            new Claim("groups", "group-1"),
            new Claim("groups", "group-2")
        );

        Assert.Equal([("group", "group-1"), ("group", "group-2")], ToPairs(mapped));
    }

    [Fact]
    public void Map_WhenTheUpstreamNameDiffersInCase_IsNotASource()
    {
        var mapped = Map(
            new ConnectionClaimMapping
            {
                Claims = new Dictionary<string, ImmutableArray<string>> { ["name"] = ["name"] },
            },
            new Claim("Name", "User")
        );

        Assert.Empty(mapped.Claims);
    }

    [Fact]
    public void Map_WhenTheMappingListsNoClaims_AppliesTheStrategysDefault()
    {
        var mapped = Map(
            new ConnectionClaimMapping(),
            new Claim("name", "User"),
            new Claim("department", "sales")
        );

        Assert.Equal([("name", "User")], ToPairs(mapped));
    }

    [Fact]
    public void Map_WhenTheMappingIsAnEmptyObject_CopiesNothing()
    {
        var mapping = new ConnectionClaimMapping
        {
            Claims = new Dictionary<string, ImmutableArray<string>>(),
        };

        var mapped = Map(mapping, new Claim("name", "User"));

        Assert.Empty(mapped.Claims);
    }

    [Fact]
    public void Map_WhenAClaimHasAValueType_KeepsItAndNotItsIssuer()
    {
        var mapped = Map(
            new ConnectionClaimMapping
            {
                Claims = new Dictionary<string, ImmutableArray<string>> { ["age"] = ["age"] },
            },
            new Claim("age", "42", ClaimValueTypes.Integer64, "https://upstream.example")
        );

        var claim = Assert.Single(mapped.Claims);
        Assert.Equal(ClaimValueTypes.Integer64, claim.ValueType);
        Assert.Equal(ClaimsIdentity.DefaultIssuer, claim.Issuer);
    }

    [Theory]
    [InlineData("true", ClaimValueTypes.Boolean)]
    [InlineData("true", ClaimValueTypes.String)]
    [InlineData("True", ClaimValueTypes.String)]
    public void Map_WhenTheProviderAssertsATrustedAddressVerified_IsVerified(
        string assertion,
        string valueType
    )
    {
        var mapped = Map(
            TrustsPartner(),
            new Claim("email", Address),
            new Claim("email_verified", assertion, valueType)
        );

        Assert.True(mapped.IsEmailVerified);
    }

    [Theory]
    [InlineData("User@PARTNER.example", "partner.example")]
    [InlineData("user@partner.example", "Partner.Example")]
    [InlineData("user@bücher.example", "xn--bcher-kva.example")]
    [InlineData("user@xn--bcher-kva.example", "bücher.example")]
    public void Map_WhenTheDomainDiffersOnlyInForm_IsVerified(string address, string trustedDomain)
    {
        var mapping = new ConnectionClaimMapping
        {
            Claims = MapsEmail,
            TrustedEmailDomains = ["other.example", trustedDomain],
        };

        var mapped = Map(mapping, new Claim("email", address), new Claim("email_verified", "true"));

        Assert.True(mapped.IsEmailVerified);
    }

    [Theory]
    [InlineData("user@other.example")]
    [InlineData("user@mail.partner.example")]
    [InlineData("user@partner.example.other.example")]
    [InlineData("user@partner.example.")]
    [InlineData("partner.example")]
    [InlineData("@partner.example")]
    [InlineData("user@")]
    [InlineData("")]
    [InlineData("victim@other.example,user@partner.example")]
    [InlineData("victim@other.example user@partner.example")]
    [InlineData("victim@other.example@partner.example")]
    [InlineData("User <user@partner.example>")]
    [InlineData("\"victim@other.example\"@partner.example")]
    [InlineData("user@partner.example\n")]
    [InlineData("user\n@partner.example")]
    public void Map_WhenTheValueIsNotOneTrustedAddress_IsNotVerified(string address)
    {
        var mapped = Map(
            TrustsPartner(trustUnmarkedEmail: true),
            new Claim("email", address),
            new Claim("email_verified", "true")
        );

        Assert.Equal([("email", address)], ToPairs(mapped));
        Assert.False(mapped.IsEmailVerified);
    }

    [Fact]
    public void Map_WhenTheConnectionTrustsNoDomain_IsNotVerified()
    {
        var mapped = Map(
            new ConnectionClaimMapping { Claims = MapsEmail, TrustUnmarkedEmail = true },
            new Claim("email", Address),
            new Claim("email_verified", "true")
        );

        Assert.False(mapped.IsEmailVerified);
    }

    [Fact]
    public void Map_WhenTheProviderAssertsTwoAddresses_IsNotVerified()
    {
        var mapped = Map(
            TrustsPartner(),
            new Claim("email", Address),
            new Claim("email", "other@partner.example"),
            new Claim("email_verified", "true")
        );

        Assert.Equal(2, mapped.Claims.Length);
        Assert.False(mapped.IsEmailVerified);
    }

    [Fact]
    public void Map_WhenTwoTargetsNameTheEmailInAnotherCase_IsNotVerified()
    {
        var mapping = new ConnectionClaimMapping
        {
            Claims = new Dictionary<string, ImmutableArray<string>>
            {
                ["Email"] = ["upn"],
                ["email"] = ["email"],
            },
            TrustedEmailDomains = ["partner.example"],
        };

        var mapped = Map(
            mapping,
            new Claim("upn", "victim@other.example"),
            new Claim("email", Address),
            new Claim("email_verified", "true")
        );

        Assert.False(mapped.IsEmailVerified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Map_WhenTheProviderAssertsNothingAboutTheAddress_FollowsTheSwitch(
        bool trustUnmarkedEmail
    )
    {
        var mapped = Map(TrustsPartner(trustUnmarkedEmail), new Claim("email", Address));

        Assert.Equal(trustUnmarkedEmail, mapped.IsEmailVerified);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("yes")]
    public void Map_WhenTheAssertionIsNotTrue_IsFinal(string assertion)
    {
        var mapped = Map(
            TrustsPartner(trustUnmarkedEmail: true),
            new Claim("email", Address),
            new Claim("email_verified", assertion)
        );

        Assert.False(mapped.IsEmailVerified);
    }

    [Fact]
    public void Map_WhenTheAssertionsDisagree_IsNotVerified()
    {
        var mapped = Map(
            TrustsPartner(trustUnmarkedEmail: true),
            new Claim("email", Address),
            new Claim("email_verified", "true"),
            new Claim("email_verified", "false")
        );

        Assert.False(mapped.IsEmailVerified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Map_WhenTheAddressIsReadFromAnotherClaim_IgnoresTheAssertion(
        bool trustUnmarkedEmail
    )
    {
        var mapping = new ConnectionClaimMapping
        {
            Claims = new Dictionary<string, ImmutableArray<string>>
            {
                ["email"] = ["upn", "email"],
            },
            TrustedEmailDomains = ["partner.example"],
            TrustUnmarkedEmail = trustUnmarkedEmail,
        };

        var mapped = Map(
            mapping,
            new Claim("upn", Address),
            new Claim("email", "other@partner.example"),
            new Claim("email_verified", "true")
        );

        Assert.Equal([("email", Address)], ToPairs(mapped));
        Assert.Equal(trustUnmarkedEmail, mapped.IsEmailVerified);
    }

    [Fact]
    public void Map_WhenTheMappingProducesNoEmail_IsNotVerified()
    {
        var mapped = Map(
            TrustsPartner(trustUnmarkedEmail: true),
            new Claim("email_verified", "true")
        );

        Assert.Empty(mapped.Claims);
        Assert.False(mapped.IsEmailVerified);
    }

    #endregion
}
