// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Moq;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

public sealed class OpenIdRateLimitSurfaceTests : BaseTests
{
    private Mock<ITenantRateLimiter> MockRateLimiter { get; }

    private Mock<OpenIdContext> MockContext { get; }

    private DefaultHttpContext HttpContext { get; } = new();

    private OpenIdRateLimitSurface Surface { get; }

    public OpenIdRateLimitSurfaceTests()
    {
        MockRateLimiter = CreateStrictMock<ITenantRateLimiter>();
        MockContext = CreateStrictMock<OpenIdContext>();
        Surface = new OpenIdRateLimitSurface(MockRateLimiter.Object);
    }

    #region Scaffolding

    private void SetupFeature()
    {
        var mockFeature = CreateStrictMock<IOpenIdContextFeature>();
        mockFeature.Setup(x => x.OpenIdContext).Returns(MockContext.Object).Verifiable();
        HttpContext.Features.Set(mockFeature.Object);
    }

    #endregion

    #region Name Tests

    [Fact]
    public void Name_Always_IsTheOpenIdSurface()
    {
        Assert.Equal(OpenIdRateLimitSurfaces.OpenId, Surface.Name);
    }

    #endregion

    #region GetScopeAsync Tests

    [Fact]
    public async Task GetScopeAsync_WhenTheGatePublishedTheContext_ReturnsTheTenantsScope()
    {
        SetupFeature();
        var scope = CreateStrictMock<RateLimitScope>().Object;
        MockRateLimiter
            .Setup(x => x.CreateScope(MockContext.Object, null))
            .Returns(scope)
            .Verifiable();

        var result = await Surface.GetScopeAsync(HttpContext, CancellationToken.None);

        Assert.Same(scope, result);
    }

    [Fact]
    public async Task GetScopeAsync_WithoutAnOpenIdContext_ReturnsNull()
    {
        var result = await Surface.GetScopeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    #endregion

    #region GetRefusalBody Tests

    [Fact]
    public void GetRefusalBody_WhenTheGatePublishedTheContext_ReturnsTheTemporarilyUnavailableError()
    {
        SetupFeature();
        // The error is the value-provider shim the testing conventions allow as a loose mock.
        var mockError = CreateLooseMock<IOpenIdError>();
        mockError.SetupAllProperties();
        var mockErrorFactory = CreateStrictMock<IOpenIdErrorFactory>();
        mockErrorFactory
            .Setup(x => x.Create(OpenIdProtocol.ErrorCodes.TemporarilyUnavailable))
            .Returns(mockError.Object)
            .Verifiable();
        MockContext.Setup(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();

        var result = Surface.GetRefusalBody(HttpContext, TimeSpan.FromSeconds(1.5));

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, mockError.Object.StatusCode);
    }

    [Fact]
    public void GetRefusalBody_WithoutAnOpenIdContext_ReturnsNull()
    {
        var result = Surface.GetRefusalBody(HttpContext, TimeSpan.FromSeconds(1));

        Assert.Null(result);
    }

    #endregion
}
