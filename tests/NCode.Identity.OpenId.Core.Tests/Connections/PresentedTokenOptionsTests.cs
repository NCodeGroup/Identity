// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Identity.OpenId.Connections;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class PresentedTokenOptionsTests
{
    private static JsonElement Parse(string json) => JsonElement.Parse(json);

    #region TryParse Tests

    [Fact]
    public void TryParse_WhenObjectIsEmpty_ReturnsOptionsWithNoUse()
    {
        var element = Parse("{}");

        var result = PresentedTokenOptions.TryParse(element, out var options, out var error);

        Assert.True(result);
        Assert.NotNull(options);
        Assert.Null(error);
        Assert.Empty(options.Uses);
        Assert.Empty(options.Audiences);
    }

    [Fact]
    public void TryParse_WhenUsesAndAudiencesAreValid_ReturnsOptions()
    {
        var element = Parse(
            """{"uses":["subject_token","assertion"],"audiences":{"subject_token":["client-a","client-b"]}}"""
        );

        var result = PresentedTokenOptions.TryParse(element, out var options, out var error);

        Assert.True(result);
        Assert.NotNull(options);
        Assert.Null(error);
        Assert.Equal(new[] { "subject_token", "assertion" }, options.Uses.ToArray());
        Assert.Equal(
            new[] { "client-a", "client-b" },
            options.Audiences["subject_token"].ToArray()
        );
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"uses\"")]
    [InlineData("null")]
    [InlineData("""{"other":["subject_token"]}""")]
    [InlineData("""{"uses":[]}""")]
    [InlineData("""{"uses":"subject_token"}""")]
    [InlineData("""{"uses":[""]}""")]
    [InlineData("""{"uses":[1]}""")]
    [InlineData("""{"audiences":[]}""")]
    [InlineData("""{"audiences":{"subject_token":[]}}""")]
    [InlineData("""{"audiences":{"subject_token":"client-a"}}""")]
    [InlineData("""{"audiences":{"subject_token":[""]}}""")]
    public void TryParse_WhenDocumentIsRefused_ReturnsFalseWithPrefixedError(string json)
    {
        var element = Parse(json);

        var result = PresentedTokenOptions.TryParse(element, out var options, out var error);

        Assert.False(result);
        Assert.Null(options);
        Assert.NotNull(error);
        Assert.StartsWith("presented_tokens: ", error, StringComparison.Ordinal);
    }

    #endregion

    #region Allows Tests

    [Fact]
    public void Allows_WhenUseIsListed_ReturnsTrue()
    {
        var element = Parse("""{"uses":["subject_token"]}""");
        var parsed = PresentedTokenOptions.TryParse(element, out var options, out _);
        Assert.True(parsed);
        Assert.NotNull(options);

        Assert.True(options.Allows(PresentedTokenUses.SubjectToken));
    }

    [Fact]
    public void Allows_WhenUseIsNotListed_ReturnsFalse()
    {
        var element = Parse("""{"uses":["subject_token"]}""");
        var parsed = PresentedTokenOptions.TryParse(element, out var options, out _);
        Assert.True(parsed);
        Assert.NotNull(options);

        Assert.False(options.Allows(PresentedTokenUses.Assertion));
    }

    [Fact]
    public void Allows_WhenOptionsAreEmpty_ReturnsFalse()
    {
        Assert.False(PresentedTokenOptions.Empty.Allows(PresentedTokenUses.SubjectToken));
    }

    #endregion
}
