// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Xunit;

namespace NCode.Identity.AspNetCore.Tests;

public sealed class RateLimitingEndpointExtensionsTests : BaseTests
{
    #region RateLimiting Tests

    [Fact]
    public void RateLimiting_WithoutAnEndpoint_IsNull()
    {
        Endpoint? endpoint = null;

        Assert.Null(endpoint.RateLimiting);
    }

    [Fact]
    public void RateLimiting_WhenTheEndpointNamesNeither_IsNull()
    {
        var endpoint = new Endpoint(null, EndpointMetadataCollection.Empty, "test");

        Assert.Null(endpoint.RateLimiting);
    }

    [Fact]
    public void RateLimiting_WhenTheEndpointNamesASurfaceAndThenOptsOut_IsTheOptOut()
    {
        var surface = RateLimitingMetadata.ForSurface("surface");
        var metadata = new EndpointMetadataCollection(surface, RateLimitingMetadata.Disabled);
        var endpoint = new Endpoint(null, metadata, "test");

        Assert.Same(RateLimitingMetadata.Disabled, endpoint.RateLimiting);
    }

    [Fact]
    public void RateLimiting_WhenAnAttributeNamesTheSurface_IsTheAttribute()
    {
        var attribute = new LimitedAttribute();
        var metadata = new EndpointMetadataCollection(RateLimitingMetadata.Disabled, attribute);
        var endpoint = new Endpoint(null, metadata, "test");

        Assert.Same(attribute, endpoint.RateLimiting);
    }

    #endregion

    /// <summary>
    /// An endpoint attribute that names the surface of what it marks, as a package's own marker attribute does.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    private sealed class LimitedAttribute : Attribute, IRateLimitingMetadata
    {
        /// <inheritdoc />
        public string? Surface => "surface";
    }
}
