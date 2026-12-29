// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Buffers;
using NCode.Identity.Bff.RateLimiting;
using Xunit;

namespace NCode.Identity.Bff.Tests.RateLimiting;

public sealed class BffRateLimitPageTests
{
    #region Scaffolding

    private static DefaultHttpContext CreateContext(string method)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = method;
        httpContext.Response.Body = new MemoryStream();
        return httpContext;
    }

    private static string ReadBody(HttpContext httpContext)
    {
        var body = (MemoryStream)httpContext.Response.Body;
        return SecureEncoding.UTF8.GetString(body.ToArray());
    }

    #endregion

    #region GetPage Tests

    [Fact]
    public void GetPage_WhenTheWaitHasAFraction_TellsTheWholeSecondsRoundedUp()
    {
        var page = BffRateLimitPage.GetPage(TimeSpan.FromSeconds(4.2));

        Assert.Contains("Try again in 5 second(s).", page, StringComparison.Ordinal);
    }

    #endregion

    #region ExecuteAsync Tests

    [Fact]
    public async Task ExecuteAsync_ForAGet_WritesThePageUnderAPolicyThatAllowsNothing()
    {
        var httpContext = CreateContext(HttpMethods.Get);
        var result = new BffRateLimitPage(TimeSpan.FromSeconds(30));

        await result.ExecuteAsync(httpContext);

        var headers = httpContext.Response.Headers;
        Assert.Equal("text/html; charset=utf-8", httpContext.Response.ContentType);
        Assert.Equal(
            "default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
            headers.ContentSecurityPolicy.ToString()
        );
        Assert.Equal("DENY", headers.XFrameOptions.ToString());
        Assert.Equal("nosniff", headers.XContentTypeOptions.ToString());
        Assert.Equal("no-store, no-cache, max-age=0", headers.CacheControl.ToString());
        Assert.Equal(BffRateLimitPage.GetPage(TimeSpan.FromSeconds(30)), ReadBody(httpContext));
    }

    [Fact]
    public async Task ExecuteAsync_ForAHead_WritesTheHeadersAndNoBody()
    {
        var httpContext = CreateContext(HttpMethods.Head);
        var result = new BffRateLimitPage(TimeSpan.FromSeconds(30));

        await result.ExecuteAsync(httpContext);

        Assert.Equal("text/html; charset=utf-8", httpContext.Response.ContentType);
        Assert.Empty(ReadBody(httpContext));
    }

    #endregion
}
