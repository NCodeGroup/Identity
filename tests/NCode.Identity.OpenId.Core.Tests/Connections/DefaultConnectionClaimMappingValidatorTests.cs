// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class DefaultConnectionClaimMappingValidatorTests : BaseTests
{
    private static string? Validate(string mappingJson, IReadOnlySettingCollection settings)
    {
        var catalog = new DefaultServerOwnedClaimTypeCatalog([
            new DefaultServerOwnedClaimTypeDataSource(),
        ]);
        var validator = new DefaultConnectionClaimMappingValidator(catalog);

        var claimMapping = JsonSerializer.Deserialize<JsonElement>(mappingJson);
        return validator.Validate(claimMapping, settings);
    }

    // A mapping with no claim type of its own never reads the tenant's settings, which a strict mock without a setup
    // proves.
    private string? Validate(string mappingJson) =>
        Validate(mappingJson, CreateStrictMock<IReadOnlySettingCollection>().Object);

    // The tenant's subject claim types are read only for a claim type that no package registered.
    private string? ValidateAgainstTenant(string mappingJson)
    {
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        settings
            .Setup(x => x.GetValue(OpenIdSettingKeys.SubjectClaimTypes))
            .Returns(["sub", "employee_number"])
            .Verifiable();
        return Validate(mappingJson, settings.Object);
    }

    #region Validate Tests

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"claims":{}}""")]
    public void Validate_WhenTheMappingIsValid_ReturnsNull(string mappingJson)
    {
        Assert.Null(Validate(mappingJson));
    }

    [Fact]
    public void Validate_WhenEveryMemberIsSet_ReturnsNull()
    {
        const string mappingJson = """
            {
              "claims": {
                "name": ["name"],
                "preferred_username": ["preferred_username", "upn"],
                "department": ["https://claims.partner.example/department"],
                "employee": ["sub"]
              },
              "trusted_email_domains": ["partner.example", "bücher.example"],
              "trust_unmarked_email": false,
              "trust_authentication_methods": true
            }
            """;

        Assert.Null(ValidateAgainstTenant(mappingJson));
    }

    [Fact]
    public void Validate_WhenAMappingIsSerialized_ReturnsNull()
    {
        var mapping = JsonSerializer.Serialize(new ConnectionClaimMapping());

        Assert.Null(Validate(mapping));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"name\"")]
    public void Validate_WhenTheMappingIsNotAnObject_ReturnsADescription(string mappingJson)
    {
        Assert.Equal("The claim mapping must be a JSON object.", Validate(mappingJson));
    }

    [Theory]
    [InlineData("""{"template":"x"}""", "'template'")]
    [InlineData("""{"Claims":{}}""", "'Claims'")]
    public void Validate_WhenAMemberIsUnknown_NamesIt(string mappingJson, string expected)
    {
        var error = Validate(mappingJson);

        Assert.NotNull(error);
        Assert.Contains($"unknown member {expected}", error);
    }

    [Theory]
    [InlineData("amr")]
    [InlineData("email_verified")]
    [InlineData("Email_Verified")]
    [InlineData("urn:ncode:identity:connection")]
    [InlineData("employee_number")]
    public void Validate_WhenTheServerOwnsATarget_NamesIt(string target)
    {
        var error = ValidateAgainstTenant(
            $$$"""{"claims":{"name":["name"],"{{{target}}}":["x"]}}"""
        );

        Assert.NotNull(error);
        Assert.Contains($"'{target}', which only the server states", error);
    }

    [Theory]
    [InlineData("""{"claims":{"":["x"]}}""", "'', which is empty")]
    [InlineData("""{"claims":{"a b":["x"]}}""", "'a b', which is empty or contains white space")]
    public void Validate_WhenATargetIsMalformedOrRepeated_NamesIt(
        string mappingJson,
        string expected
    )
    {
        var error = Validate(mappingJson);

        Assert.NotNull(error);
        Assert.Contains(expected, error);
    }

    [Fact]
    public void Validate_WhenATargetIsRepeatedInAnotherCase_NamesIt()
    {
        var error = ValidateAgainstTenant("""{"claims":{"email":["email"],"Email":["upn"]}}""");

        Assert.NotNull(error);
        Assert.Contains("'Email' more than once", error);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"name\"")]
    [InlineData("[1]")]
    [InlineData("[\"name\",\"\"]")]
    public void Validate_WhenATargetHasNoSourceList_NamesIt(string sourcesJson)
    {
        var error = ValidateAgainstTenant($$$"""{"claims":{"name":{{{sourcesJson}}}}}""");

        Assert.NotNull(error);
        Assert.Contains("at least one upstream claim type for 'name'", error);
    }

    [Theory]
    [InlineData("*.partner.example")]
    [InlineData("@partner.example")]
    [InlineData("")]
    public void Validate_WhenADomainIsMalformed_NamesIt(string domain)
    {
        var error = Validate($$"""{"trusted_email_domains":["partner.example","{{domain}}"]}""");

        Assert.NotNull(error);
        Assert.Contains(
            $"'trusted_email_domains' member of the claim mapping lists '{domain}'",
            error
        );
    }

    [Theory]
    [InlineData("""{"claims":null}""", "'claims'")]
    [InlineData("""{"claims":["name"]}""", "'claims'")]
    [InlineData("""{"trusted_email_domains":null}""", "'trusted_email_domains'")]
    [InlineData("""{"trusted_email_domains":"partner.example"}""", "'trusted_email_domains'")]
    [InlineData("""{"trusted_email_domains":[1]}""", "'trusted_email_domains'")]
    [InlineData("""{"trust_unmarked_email":"true"}""", "'trust_unmarked_email'")]
    [InlineData("""{"trust_authentication_methods":1}""", "'trust_authentication_methods'")]
    public void Validate_WhenAMemberHasTheWrongType_NamesIt(string mappingJson, string expected)
    {
        var error = Validate(mappingJson);

        Assert.NotNull(error);
        Assert.Contains($"The {expected} member of the claim mapping must be", error);
    }

    #endregion
}
