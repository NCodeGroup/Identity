// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Metrics;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Metrics;

public sealed class OpenIdMetricsGateTests : BaseTests
{
    private const string EndpointName = "token_endpoint";

    private OpenIdMetricsGate Gate { get; } = new();

    #region Scaffolding

    private static DefaultHttpContext CreateHttpContext(string? endpointName)
    {
        var httpContext = new DefaultHttpContext();
        var metadata = endpointName is null
            ? new EndpointMetadataCollection()
            : new EndpointMetadataCollection(new EndpointNameMetadata(endpointName));
        httpContext.SetEndpoint(new Endpoint(_ => Task.CompletedTask, metadata, "test"));
        return httpContext;
    }

    #endregion

    #region InvokeAsync Tests

    [Fact]
    public async Task InvokeAsync_WhenTheEndpointIsNamed_TagsTheRequestWithTheEndpointName()
    {
        var httpContext = CreateHttpContext(EndpointName);
        var tagsFeature = new TestHttpMetricsTagsFeature();
        httpContext.Features.Set<IHttpMetricsTagsFeature>(tagsFeature);

        var result = await Gate.InvokeAsync(httpContext, CancellationToken.None);

        Assert.Null(result);
        var tag = Assert.Single(tagsFeature.Tags);
        Assert.Equal(OpenIdMetricAttributes.Endpoint, tag.Key);
        Assert.Equal(EndpointName, tag.Value);
    }

    [Fact]
    public async Task InvokeAsync_WhenTheEndpointIsUnnamed_AddsNoTag()
    {
        var httpContext = CreateHttpContext(endpointName: null);
        var tagsFeature = new TestHttpMetricsTagsFeature();
        httpContext.Features.Set<IHttpMetricsTagsFeature>(tagsFeature);

        await Gate.InvokeAsync(httpContext, CancellationToken.None);

        Assert.Empty(tagsFeature.Tags);
    }

    [Fact]
    public async Task InvokeAsync_WhenNoMetricsAreCollected_LetsTheEndpointRun()
    {
        var httpContext = CreateHttpContext(EndpointName);

        var result = await Gate.InvokeAsync(httpContext, CancellationToken.None);

        Assert.Null(result);
    }

    #endregion
}
