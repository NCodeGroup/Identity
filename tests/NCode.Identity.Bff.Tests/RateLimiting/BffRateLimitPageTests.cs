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

    private static async ValueTask<DefaultHttpContext> ExecuteAsync(
        string method,
        TimeSpan retryAfter,
        CancellationToken cancellationToken
    )
    {
        var httpContext = CreateContext(method);
        httpContext.RequestAborted = cancellationToken;
        var result = new BffRateLimitPage(retryAfter);

        await result.ExecuteAsync(httpContext);

        return httpContext;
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
    public async Task ExecuteAsync_ForAGet_WritesTheHtmlContentType()
    {
        var httpContext = await ExecuteAsync(
            HttpMethods.Get,
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );

        Assert.Equal("text/html; charset=utf-8", httpContext.Response.ContentType);
    }

    [Fact]
    public async Task ExecuteAsync_ForAGet_WritesAContentSecurityPolicyThatAllowsNothing()
    {
        var httpContext = await ExecuteAsync(
            HttpMethods.Get,
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );

        Assert.Equal(
            "default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
            httpContext.Response.Headers.ContentSecurityPolicy.ToString()
        );
    }

    [Fact]
    public async Task ExecuteAsync_ForAGet_DeniesFraming()
    {
        var httpContext = await ExecuteAsync(
            HttpMethods.Get,
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );

        Assert.Equal("DENY", httpContext.Response.Headers.XFrameOptions.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_ForAGet_ForbidsContentTypeSniffing()
    {
        var httpContext = await ExecuteAsync(
            HttpMethods.Get,
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );

        Assert.Equal("nosniff", httpContext.Response.Headers.XContentTypeOptions.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_ForAGet_ForbidsCaching()
    {
        var httpContext = await ExecuteAsync(
            HttpMethods.Get,
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );

        Assert.Equal(
            "no-store, no-cache, max-age=0",
            httpContext.Response.Headers.CacheControl.ToString()
        );
    }

    [Fact]
    public async Task ExecuteAsync_ForAGet_WritesThePage()
    {
        var httpContext = await ExecuteAsync(
            HttpMethods.Get,
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );

        Assert.Equal(BffRateLimitPage.GetPage(TimeSpan.FromSeconds(30)), ReadBody(httpContext));
    }

    [Fact]
    public async Task ExecuteAsync_ForAHead_WritesNoBody()
    {
        var httpContext = await ExecuteAsync(
            HttpMethods.Head,
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );

        Assert.Empty(ReadBody(httpContext));
    }

    #endregion
}
