// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Identity.OpenId.Client.Http;
using NCode.Identity.OpenId.Client.Tokens;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests.Tokens;

public class ProtocolErrorReaderTests
{
    #region TryRead Tests

    [Fact]
    public void TryRead_WithNonStandardStatusCode_PreservesTheStatusCode()
    {
        const int statusCode = 499;
        var response = new ProviderHttpResponse(statusCode, JsonElement.Parse("""{"error":"x"}"""));

        var result = ProtocolErrorReader.TryRead(response, out var error);

        Assert.True(result);
        Assert.NotNull(error);
        Assert.Equal(statusCode, error.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"error":null}""")]
    [InlineData("""{"error":""}""")]
    [InlineData("""{"error":42}""")]
    [InlineData("""["error"]""")]
    public void TryRead_WhenTheBodyHasNoNonEmptyError_ReadsNothing(string json)
    {
        var response = new ProviderHttpResponse(400, JsonElement.Parse(json));

        var result = ProtocolErrorReader.TryRead(response, out var error);

        Assert.False(result);
        Assert.Null(error);
    }

    [Fact]
    public void TryRead_WhenTheDescriptionIsNotAString_ReadsTheErrorWithoutIt()
    {
        var json = JsonElement.Parse("""{"error":"x","error_description":42,"error_uri":"u"}""");
        var response = new ProviderHttpResponse(400, json);

        var result = ProtocolErrorReader.TryRead(response, out var error);

        Assert.True(result);
        Assert.NotNull(error);
        Assert.Null(error.ErrorDescription);
        Assert.Equal("u", error.ErrorUri);
    }

    #endregion

    #region TryReadChallenge Tests

    private static ProviderHttpResponse CreateChallenge(string? challenge) =>
        new(401, null) { WwwAuthenticate = challenge };

    [Theory]
    [InlineData(
        "Bearer error=\"invalid_token\", error_description=\"The token expired\"",
        "invalid_token",
        "The token expired"
    )]
    [InlineData(
        "Bearer realm=\"op\",error_description=\"error=\\\"forged\\\"\",error=\"insufficient_scope\"",
        "insufficient_scope",
        "error=\"forged\""
    )]
    [InlineData("DPoP algs=\"ES256 PS256\", error=use_dpop_nonce", "use_dpop_nonce", null)]
    [InlineData(
        "Bearer realm=\"op\", DPoP error=\"invalid_dpop_proof\"",
        "invalid_dpop_proof",
        null
    )]
    public void TryReadChallenge_WithAnErrorParameter_ReadsIt(
        string challenge,
        string expectedError,
        string? expectedDescription
    )
    {
        var result = ProtocolErrorReader.TryReadChallenge(
            CreateChallenge(challenge),
            out var error
        );

        Assert.True(result);
        Assert.NotNull(error);
        Assert.Equal(expectedError, error.Error);
        Assert.Equal(expectedDescription, error.ErrorDescription);
        Assert.Equal(401, error.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bearer realm=\"op\"")]
    [InlineData("Bearer error_description=\"no code\"")]
    public void TryReadChallenge_WithoutAnErrorParameter_ReadsNothing(string? challenge)
    {
        var result = ProtocolErrorReader.TryReadChallenge(
            CreateChallenge(challenge),
            out var error
        );

        Assert.False(result);
        Assert.Null(error);
    }

    #endregion
}
