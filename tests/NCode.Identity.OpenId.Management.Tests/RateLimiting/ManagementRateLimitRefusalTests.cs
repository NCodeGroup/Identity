// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.OpenId.Management.RateLimiting;

public sealed class ManagementRateLimitRefusalTests
{
    #region Create Tests

    [Fact]
    public void Create_Always_AnswersTooManyRequestsWithRetryAfterAndNoStore()
    {
        var httpContext = new DefaultHttpContext();

        var result = ManagementRateLimitRefusal.Create(httpContext, TimeSpan.FromSeconds(2.5));

        Assert.Equal(StatusCodes.Status429TooManyRequests, result.StatusCode);
        Assert.Equal(
            "The request is over a management rate limit. Retry it after the wait Retry-After gives.",
            result.ProblemDetails.Detail
        );
        Assert.Equal(3L, result.ProblemDetails.Extensions[RetryAfterProblem.MemberName]);
        Assert.Equal("3", httpContext.Response.Headers.RetryAfter.ToString());
        Assert.Equal(
            CacheControlHeaderValue.NoStoreString,
            httpContext.Response.Headers.CacheControl.ToString()
        );
    }

    [Fact]
    public void Create_WhenTheHttpContextIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ManagementRateLimitRefusal.Create(null!, TimeSpan.FromSeconds(1))
        );
    }

    #endregion
}
