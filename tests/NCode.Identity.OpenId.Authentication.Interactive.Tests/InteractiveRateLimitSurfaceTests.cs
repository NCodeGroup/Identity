// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class InteractiveRateLimitSurfaceTests : IDisposable, IAsyncLifetime
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    private Mock<ITenantRateLimitScopeProvider> MockScopes { get; }

    private ServiceProvider ServiceProvider { get; }

    private DefaultHttpContext HttpContext { get; } = new();

    public InteractiveRateLimitSurfaceTests()
    {
        MockScopes = MockRepository.Create<ITenantRateLimitScopeProvider>();
        ServiceProvider = new ServiceCollection().AddRouting().BuildServiceProvider();
    }

    public void Dispose() => MockRepository.Verify();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ServiceProvider.DisposeAsync();

    #region Helpers

    /// <summary>
    /// Creates the surface under test over the mocked scope provider, with a locale selector over one test locale.
    /// </summary>
    /// <returns>The surface.</returns>
    private InteractiveRateLimitSurface CreateSurface()
    {
        var mockCatalog = MockRepository.Create<IUiLocaleCatalog>();
        mockCatalog.SetupGet(x => x.Locales).Returns([TestLocales.Xx]).Verifiable();
        var surfacePaths = new InteractiveSurfacePaths(
            MockRepository.Create<ITenantResolver>().Object,
            ServiceProvider.GetRequiredService<TemplateBinderFactory>()
        );
        return new InteractiveRateLimitSurface(
            MockScopes.Object,
            surfacePaths,
            MockRepository.Create<ITenantEnvironmentCatalog>().Object,
            new InteractiveLocaleSelector(mockCatalog.Object)
        );
    }

    /// <summary>
    /// Publishes an <see cref="OpenIdContext"/> on the request, as the environment gate does.
    /// </summary>
    /// <returns>The published context.</returns>
    private OpenIdContext SetupFeature()
    {
        var openIdContext = MockRepository.Create<OpenIdContext>().Object;
        var mockFeature = MockRepository.Create<IOpenIdContextFeature>();
        mockFeature.SetupGet(x => x.OpenIdContext).Returns(openIdContext).Verifiable();
        HttpContext.Features.Set(mockFeature.Object);
        return openIdContext;
    }

    #endregion

    #region Name Tests

    [Fact]
    public void Name_Always_IsTheInteractiveAuthenticationSurface()
    {
        var surface = CreateSurface();

        Assert.Equal(OpenIdRateLimitSurfaces.InteractiveAuthentication, surface.Name);
    }

    #endregion

    #region GetScopeAsync Tests

    [Fact]
    public async Task GetScopeAsync_WhenTheGatePublishedTheContext_ReturnsTheTenantsScope()
    {
        var surface = CreateSurface();
        var openIdContext = SetupFeature();
        var scope = MockRepository.Create<RateLimitScope>().Object;
        MockScopes.Setup(x => x.GetScope(openIdContext)).Returns(scope).Verifiable();

        var result = await surface.GetScopeAsync(HttpContext, CancellationToken.None);

        Assert.Same(scope, result);
    }

    [Fact]
    public async Task GetScopeAsync_WithoutAnOpenIdContext_ReturnsNull()
    {
        var surface = CreateSurface();

        var result = await surface.GetScopeAsync(HttpContext, CancellationToken.None);

        Assert.Null(result);
    }

    #endregion

    #region GetRefusalBody Tests

    [Fact]
    public void GetRefusalBody_WhenTheRequestIsNotANavigation_ReturnsNullForTheGatesProblemDocument()
    {
        var surface = CreateSurface();
        HttpContext.Request.Headers["Sec-Fetch-Mode"] = "cors";

        var result = surface.GetRefusalBody(HttpContext, TimeSpan.FromSeconds(1));

        Assert.Null(result);
    }

    [Fact]
    public void GetRefusalBody_WithoutTheFetchModeHeader_ReturnsNullForTheGatesProblemDocument()
    {
        var surface = CreateSurface();

        var result = surface.GetRefusalBody(HttpContext, TimeSpan.FromSeconds(1));

        Assert.Null(result);
    }

    [Fact]
    public void GetRefusalBody_WhenANavigationHasNoOpenIdContext_ReturnsNull()
    {
        var surface = CreateSurface();
        HttpContext.Request.Headers["Sec-Fetch-Mode"] = "navigate";

        var result = surface.GetRefusalBody(HttpContext, TimeSpan.FromSeconds(1));

        Assert.Null(result);
    }

    #endregion
}
