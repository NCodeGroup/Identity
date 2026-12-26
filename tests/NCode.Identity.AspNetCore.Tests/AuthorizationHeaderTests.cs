// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace NCode.Identity.AspNetCore.Tests;

public sealed class AuthorizationHeaderTests
{
    private static HttpRequest CreateRequest(params string[] authorization)
    {
        var httpContext = new DefaultHttpContext();
        if (authorization.Length > 0)
            httpContext.Request.Headers.Authorization = new StringValues(authorization);

        return httpContext.Request;
    }

    #region TryReadToken Tests

    [Theory]
    [InlineData("DPoP")]
    [InlineData("Bearer")]
    public void TryReadToken_WhenTheHeaderNamesTheScheme_ReturnsTheToken(string scheme)
    {
        var request = CreateRequest($"{scheme} a.b.c");

        var result = AuthorizationHeader.TryReadToken(request, scheme, out var token);

        Assert.True(result);
        Assert.Equal("a.b.c", token);
    }

    [Theory]
    [InlineData("dpop a.b.c")]
    [InlineData("DPOP a.b.c")]
    public void TryReadToken_WhenTheSchemeDiffersInCase_ReturnsTheToken(string authorization)
    {
        var request = CreateRequest(authorization);

        var result = AuthorizationHeader.TryReadToken(request, "DPoP", out var token);

        Assert.True(result);
        Assert.Equal("a.b.c", token);
    }

    [Fact]
    public void TryReadToken_WhenTheTokenHasSurroundingSpace_ReturnsTheTrimmedToken()
    {
        var request = CreateRequest("DPoP   a.b.c  ");

        var result = AuthorizationHeader.TryReadToken(request, "DPoP", out var token);

        Assert.True(result);
        Assert.Equal("a.b.c", token);
    }

    [Fact]
    public void TryReadToken_WhenTheHeaderIsMissing_ReturnsFalse()
    {
        var request = CreateRequest();

        var result = AuthorizationHeader.TryReadToken(request, "DPoP", out var token);

        Assert.False(result);
        Assert.Null(token);
    }

    [Fact]
    public void TryReadToken_WhenTheHeaderNamesAnotherScheme_ReturnsFalse()
    {
        var request = CreateRequest("Bearer a.b.c");

        var result = AuthorizationHeader.TryReadToken(request, "DPoP", out var token);

        Assert.False(result);
        Assert.Null(token);
    }

    [Theory]
    [InlineData("DPoP")]
    [InlineData("DPoP ")]
    [InlineData("DPoP    ")]
    [InlineData("DPoPa.b.c")]
    public void TryReadToken_WhenTheTokenIsEmptyOrNotSeparated_ReturnsFalse(string authorization)
    {
        var request = CreateRequest(authorization);

        var result = AuthorizationHeader.TryReadToken(request, "DPoP", out var token);

        Assert.False(result);
        Assert.Null(token);
    }

    [Fact]
    public void TryReadToken_WhenTheHeaderHasTwoValues_ReturnsFalse()
    {
        var request = CreateRequest("Bearer a.b.c", "Bearer d.e.f");

        var result = AuthorizationHeader.TryReadToken(request, "Bearer", out var token);

        Assert.False(result);
        Assert.Null(token);
    }

    #endregion

    #region TryReadCredentials Tests

    [Fact]
    public void TryReadCredentials_WhenTheHeaderNamesTheScheme_ReturnsTheCredentials()
    {
        var request = CreateRequest("Basic dXNlcjpwYXNz");

        var result = AuthorizationHeader.TryReadCredentials(request, "Basic", out var credentials);

        Assert.True(result);
        Assert.Equal("dXNlcjpwYXNz", credentials.ToString());
    }

    [Fact]
    public void TryReadCredentials_WhenTheCredentialsAreEmpty_ReturnsFalse()
    {
        var request = CreateRequest("Basic ");

        var result = AuthorizationHeader.TryReadCredentials(request, "Basic", out var credentials);

        Assert.False(result);
        Assert.True(credentials.IsEmpty);
    }

    #endregion

    #region HasScheme Tests

    [Theory]
    [InlineData("Bearer")]
    [InlineData("bearer a.b.c")]
    [InlineData("Bearer ")]
    public void HasScheme_WhenTheHeaderNamesTheScheme_ReturnsTrue(string authorization)
    {
        var request = CreateRequest(authorization);

        var result = AuthorizationHeader.HasScheme(request, "Bearer");

        Assert.True(result);
    }

    [Theory]
    [InlineData("DPoP a.b.c")]
    [InlineData("Bearera.b.c")]
    public void HasScheme_WhenTheHeaderNamesAnotherScheme_ReturnsFalse(string authorization)
    {
        var request = CreateRequest(authorization);

        var result = AuthorizationHeader.HasScheme(request, "Bearer");

        Assert.False(result);
    }

    [Fact]
    public void HasScheme_WhenTheHeaderIsMissing_ReturnsFalse()
    {
        var request = CreateRequest();

        var result = AuthorizationHeader.HasScheme(request, "Bearer");

        Assert.False(result);
    }

    #endregion
}
