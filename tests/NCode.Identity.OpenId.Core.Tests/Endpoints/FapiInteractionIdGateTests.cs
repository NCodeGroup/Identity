// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Authentication.Endpoints;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints;

public sealed class FapiInteractionIdGateTests : BaseTests
{
    private const string HeaderName = FapiInteractionIdGate.HeaderName;

    private FapiInteractionIdGate Gate { get; } = new();

    #region InvokeAsync Tests

    [Fact]
    public async Task InvokeAsync_WhenTheRequestCarriesAUuid_EchoesItAndLetsTheEndpointRun()
    {
        var requested = Guid.NewGuid().ToString("D");
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers[HeaderName] = requested;

        var result = await Gate.InvokeAsync(httpContext, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(requested, httpContext.Response.Headers[HeaderName].ToString());
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestCarriesAMixedCaseUuid_EchoesItAsWritten()
    {
        const string requested = "90fC5b77-C23c-49E3-bB66-396f3EcD36c5";
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers[HeaderName] = requested;

        await Gate.InvokeAsync(httpContext, CancellationToken.None);

        Assert.Equal(requested, httpContext.Response.Headers[HeaderName].ToString());
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestCarriesAValueThatIsNotAUuid_RepliesWithANewUuid()
    {
        const string requested = "not-a-uuid\r\nx-injected: 1";
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers[HeaderName] = requested;

        await Gate.InvokeAsync(httpContext, CancellationToken.None);

        var actual = httpContext.Response.Headers[HeaderName].ToString();
        Assert.NotEqual(requested, actual);
        Assert.True(Guid.TryParseExact(actual, "D", out _));
    }

    [Fact]
    public async Task InvokeAsync_WhenTheRequestCarriesNoHeader_RepliesWithANewUuid()
    {
        var httpContext = new DefaultHttpContext();

        await Gate.InvokeAsync(httpContext, CancellationToken.None);

        var actual = httpContext.Response.Headers[HeaderName].ToString();
        Assert.True(Guid.TryParseExact(actual, "D", out _));
    }

    #endregion
}
