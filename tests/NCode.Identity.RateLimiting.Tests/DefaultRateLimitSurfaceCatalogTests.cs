// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class DefaultRateLimitSurfaceCatalogTests : BaseTests
{
    #region Scaffolding

    private IRateLimitSurface CreateSurface(string name)
    {
        var mockSurface = CreateStrictMock<IRateLimitSurface>();
        mockSurface.Setup(x => x.Name).Returns(name).Verifiable();
        return mockSurface.Object;
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_WhenTwoSurfacesShareAName_ThrowsNamingIt()
    {
        IRateLimitSurface[] surfaces = [CreateSurface("shared"), CreateSurface("shared")];

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultRateLimitSurfaceCatalog(surfaces, [])
        );

        Assert.Contains("'shared'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("two words")]
    public void Constructor_WhenANameIsEmptyOrContainsWhitespace_ThrowsNamingIt(string name)
    {
        IRateLimitSurface[] surfaces = [CreateSurface(name)];

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultRateLimitSurfaceCatalog(surfaces, [])
        );

        Assert.Contains($"'{name}'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_WhenAHostSurfaceNamesNoRegisteredSurface_ThrowsNamingIt()
    {
        IRateLimitSurface[] surfaces = [CreateSurface("registered")];
        HostRateLimitSurface[] hostSurfaces = [new() { Name = "misspelled" }];

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultRateLimitSurfaceCatalog(surfaces, hostSurfaces)
        );

        Assert.Contains("'misspelled'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_WhenEachHostSurfaceNamesARegisteredSurface_CatalogsTheSurfaces()
    {
        var registered = CreateSurface("registered");
        HostRateLimitSurface[] hostSurfaces = [new() { Name = "registered" }];

        var catalog = new DefaultRateLimitSurfaceCatalog([registered], hostSurfaces);

        var surface = catalog.Get("registered");
        Assert.Same(registered, surface);
    }

    #endregion

    #region Get Tests

    [Fact]
    public void Get_WhenTheSurfaceIsRegistered_ReturnsIt()
    {
        var first = CreateSurface("first");
        var second = CreateSurface("second");
        var catalog = new DefaultRateLimitSurfaceCatalog([first, second], []);

        var surface = catalog.Get("second");

        Assert.Same(second, surface);
    }

    [Fact]
    public void Get_WhenNoSurfaceIsRegisteredUnderTheName_ThrowsNamingIt()
    {
        var catalog = new DefaultRateLimitSurfaceCatalog([CreateSurface("registered")], []);

        var exception = Assert.Throws<InvalidOperationException>(() => catalog.Get("unknown"));

        Assert.Contains("'unknown'", exception.Message, StringComparison.Ordinal);
    }

    #endregion

    #region TryGet Tests

    [Fact]
    public void TryGet_WhenTheSurfaceIsRegistered_ReturnsIt()
    {
        var registered = CreateSurface("registered");
        var catalog = new DefaultRateLimitSurfaceCatalog([registered], []);

        var found = catalog.TryGet("registered", out var surface);

        Assert.True(found);
        Assert.Same(registered, surface);
    }

    [Fact]
    public void TryGet_WhenNoSurfaceIsRegisteredUnderTheName_ReturnsFalse()
    {
        var catalog = new DefaultRateLimitSurfaceCatalog([CreateSurface("registered")], []);

        var found = catalog.TryGet("unknown", out var surface);

        Assert.False(found);
        Assert.Null(surface);
    }

    #endregion
}
