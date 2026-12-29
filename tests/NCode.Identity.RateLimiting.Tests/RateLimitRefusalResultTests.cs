// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Moq;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class RateLimitRefusalResultTests : BaseTests
{
    #region ExecuteAsync Tests

    [Theory]
    [InlineData(1.2, "2")]
    [InlineData(30, "30")]
    [InlineData(0.1, "1")]
    [InlineData(0, "1")]
    public async Task ExecuteAsync_Always_AnswersTooManyRequestsWithRetryAfterInWholeSecondsAndNoStore(
        double retryAfterSeconds,
        string expectedRetryAfter
    )
    {
        var httpContext = new DefaultHttpContext();
        var result = new RateLimitRefusalResult(
            TimeSpan.FromSeconds(retryAfterSeconds),
            Results.Empty
        );

        await result.ExecuteAsync(httpContext);

        var response = httpContext.Response;
        Assert.Equal(StatusCodes.Status429TooManyRequests, response.StatusCode);
        Assert.Equal(expectedRetryAfter, response.Headers[HeaderNames.RetryAfter].ToString());
        Assert.Equal("no-store", response.Headers[HeaderNames.CacheControl].ToString());
    }

    [Fact]
    public async Task ExecuteAsync_WithABody_RunsTheBodyAfterTheStatusAndHeaders()
    {
        var httpContext = new DefaultHttpContext();
        var mockBody = CreateStrictMock<IResult>();
        mockBody
            .Setup(x => x.ExecuteAsync(httpContext))
            .Callback(() =>
            {
                Assert.Equal(StatusCodes.Status429TooManyRequests, httpContext.Response.StatusCode);
                Assert.Equal("1", httpContext.Response.Headers[HeaderNames.RetryAfter].ToString());
            })
            .Returns(Task.CompletedTask)
            .Verifiable();
        var result = new RateLimitRefusalResult(TimeSpan.FromSeconds(1), mockBody.Object);

        await result.ExecuteAsync(httpContext);

        mockBody.Verify(x => x.ExecuteAsync(httpContext), Times.Once);
    }

    #endregion
}
