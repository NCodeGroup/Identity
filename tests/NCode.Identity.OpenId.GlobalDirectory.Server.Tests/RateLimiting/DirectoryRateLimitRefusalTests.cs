// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using NCode.Identity.AspNetCore;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;

public sealed class DirectoryRateLimitRefusalTests
{
    #region Create Tests

    [Fact]
    public void Create_Always_AnswersTooManyRequestsWithTheDirectoryDetail()
    {
        var httpContext = new DefaultHttpContext();

        var result = DirectoryRateLimitRefusal.Create(httpContext, TimeSpan.FromSeconds(2.5));

        Assert.Equal(StatusCodes.Status429TooManyRequests, result.StatusCode);
        Assert.Equal("Too Many Requests", result.ProblemDetails.Title);
        Assert.Equal(
            "The request is over a directory rate limit. Retry it after the wait Retry-After gives.",
            result.ProblemDetails.Detail
        );
    }

    [Fact]
    public void Create_Always_RepeatsTheWholeSecondsOfRetryAfterInTheDocument()
    {
        var httpContext = new DefaultHttpContext();

        var result = DirectoryRateLimitRefusal.Create(httpContext, TimeSpan.FromSeconds(2.5));

        Assert.Equal(3L, result.ProblemDetails.Extensions[RetryAfterProblem.MemberName]);
        Assert.Equal("3", httpContext.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public void Create_Always_ForbidsCachingTheRefusal()
    {
        var httpContext = new DefaultHttpContext();

        DirectoryRateLimitRefusal.Create(httpContext, TimeSpan.FromSeconds(1));

        Assert.Equal(
            CacheControlHeaderValue.NoStoreString,
            httpContext.Response.Headers.CacheControl.ToString()
        );
    }

    [Fact]
    public void Create_WhenTheHttpContextIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            DirectoryRateLimitRefusal.Create(null!, TimeSpan.FromSeconds(1))
        );
    }

    #endregion
}
