// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Moq;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Tests;

public class OpenIdConnectConnectionStrategyTests : BaseTests
{
    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private string? Validate(string optionsJson)
    {
        var validator = CreateStrictMock<IConnectionClaimMappingValidator>();
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        return new OpenIdConnectConnectionStrategy(validator.Object).ValidateOptions(
            Json(optionsJson),
            settings.Object
        );
    }

    private static string Options(string members) =>
        $$"""{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"{{members}}}""";

    #region ValidateOptions Tests

    [Theory]
    [InlineData("")]
    [InlineData(""","scopes":["openid","profile"]""")]
    [InlineData(""","scopes":["profile","email","profile"]""")]
    public void ValidateOptions_WhenOptionsAreValid_IsAccepted(string members)
    {
        Assert.Null(Validate(Options(members)));
    }

    [Theory]
    [InlineData(
        """{"client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"http://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example/?a=b","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example/#a","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_authentication_method":"client_secret_basic"}""",
        "client_id: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"none"}""",
        "client_authentication_method: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1"}""",
        "client_authentication_method: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","client_secret":"x"}""",
        "client_secret: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","scopes":["a b"]}""",
        "scopes: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","scopes":"openid"}""",
        "scopes: "
    )]
    [InlineData("[]", "issuer: ")]
    public void ValidateOptions_WhenOptionsAreInvalid_IsRefusedWithTheMember(
        string optionsJson,
        string prefix
    )
    {
        var error = Validate(optionsJson);

        Assert.NotNull(error);
        Assert.StartsWith(prefix, error, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateOptions_WhenTheMappingIsInvalid_IsRefused()
    {
        var validator = CreateStrictMock<IConnectionClaimMappingValidator>();
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        validator
            .Setup(x => x.Validate(It.IsAny<JsonElement>(), settings.Object))
            .Returns("claim_mapping: invalid.")
            .Verifiable();
        var strategy = new OpenIdConnectConnectionStrategy(validator.Object);

        var error = strategy.ValidateOptions(
            Json(Options(""","claim_mapping":{"claims":{}}""")),
            settings.Object
        );

        Assert.Equal("claim_mapping: invalid.", error);
    }

    #endregion

    #region ValidateOptionsChange Tests

    [Fact]
    public void ValidateOptionsChange_WhenTheIssuerChangesWithDependents_IsRefused()
    {
        var strategy = new OpenIdConnectConnectionStrategy(
            CreateStrictMock<IConnectionClaimMappingValidator>().Object
        );

        var error = strategy.ValidateOptionsChange(
            Json(Options("")),
            Json(Options("").Replace("https://idp.example", "https://other.example")),
            hasDependents: true
        );

        Assert.Equal("issuer: cannot change while the connection has federated identities.", error);
    }

    [Fact]
    public void ValidateOptionsChange_WhenTheIssuerChangesWithoutDependents_IsAllowed()
    {
        var strategy = new OpenIdConnectConnectionStrategy(
            CreateStrictMock<IConnectionClaimMappingValidator>().Object
        );

        var error = strategy.ValidateOptionsChange(
            Json(Options("")),
            Json(Options("").Replace("https://idp.example", "https://other.example")),
            hasDependents: false
        );

        Assert.Null(error);
    }

    #endregion

    #region Parse Tests

    [Fact]
    public void Parse_WhenScopesLackOpenId_SendsOpenIdFirst()
    {
        var parsed = OpenIdConnectConnectionOptions.TryParse(
            Json(Options(""","scopes":["email","openid","email"]""")),
            out var options,
            out _
        );

        Assert.True(parsed);
        Assert.Equal(["openid", "email"], [.. options!.Scopes]);
    }

    [Fact]
    public void Parse_WhenScopesAreOmitted_UsesTheDefaults()
    {
        var parsed = OpenIdConnectConnectionOptions.TryParse(
            Json(Options("")),
            out var options,
            out _
        );

        Assert.True(parsed);
        Assert.Equal(["openid", "profile", "email"], [.. options!.Scopes]);
    }

    #endregion
}
