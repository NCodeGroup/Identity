// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Primitives;
using NCode.LiveCollections;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class DefaultRateLimitDescriptorCatalogTests : BaseTests
{
    private const string Surface = "surface";

    private const string Stage = "test";

    #region Scaffolding

    private static DefaultRateLimitDescriptorCatalog CreateCatalog(
        params IEnumerable<RateLimitDescriptor>[] dataSources
    ) => new([.. dataSources.Select(items => new StaticDataSource<RateLimitDescriptor>(items))]);

    private static RateLimitDescriptor CreateDescriptor(
        string name,
        string stage = Stage,
        int order = 0,
        TimeSpan? window = null,
        string[]? surfaces = null,
        int? defaultLimit = null
    ) =>
        new()
        {
            Name = name,
            Surfaces = [.. surfaces ?? [Surface]],
            Stage = stage,
            Order = order,
            Window = window ?? TimeSpan.FromMinutes(1),
            DefaultLimit = defaultLimit,
            PartitionValueSelector = static _ => string.Empty,
        };

    #endregion

    #region GetStage Tests

    [Fact]
    public void GetStage_ReturnsTheStageDescriptorsByOrderThenName()
    {
        var descriptors = new[]
        {
            CreateDescriptor("b", order: 200),
            CreateDescriptor("c", order: 100),
            CreateDescriptor("other", stage: "other_stage", order: 50),
            CreateDescriptor("a", order: 200),
            CreateDescriptor("B", order: 200),
            CreateDescriptor("elsewhere", order: 50, surfaces: ["other_surface"]),
        };

        var catalog = CreateCatalog(descriptors[..2], descriptors[2..]);

        var actual = catalog.GetStage(Surface, Stage);

        Assert.Equal(["c", "B", "a", "b"], actual.Select(descriptor => descriptor.Name));
    }

    [Fact]
    public void GetStage_WhenADescriptorCountsSeveralSurfaces_ReturnsItForEach()
    {
        var descriptor = CreateDescriptor("shared", surfaces: [Surface, "other_surface"]);
        var catalog = CreateCatalog([descriptor]);

        var first = catalog.GetStage(Surface, Stage);
        var second = catalog.GetStage("other_surface", Stage);

        var firstDescriptor = Assert.Single(first);
        var secondDescriptor = Assert.Single(second);
        Assert.Same(descriptor, firstDescriptor);
        Assert.Same(descriptor, secondDescriptor);
    }

    [Fact]
    public void GetStage_WhenNothingIsRegisteredForTheStage_ReturnsEmpty()
    {
        var descriptor = CreateDescriptor("other", stage: "other_stage");
        var catalog = CreateCatalog([descriptor]);

        var actual = catalog.GetStage(Surface, Stage);

        Assert.True(actual.IsEmpty);
    }

    #endregion

    #region TryGet Tests

    [Fact]
    public void TryGet_WhenADescriptorOfTheNameIsRegistered_ReturnsIt()
    {
        var descriptor = CreateDescriptor("limit");
        var catalog = CreateCatalog([descriptor]);

        var found = catalog.TryGet("limit", out var actual);

        Assert.True(found);
        Assert.Same(descriptor, actual);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("LIMIT")]
    public void TryGet_WhenNoDescriptorOfTheNameIsRegistered_ReturnsFalse(string name)
    {
        var catalog = CreateCatalog([CreateDescriptor("limit")]);

        var found = catalog.TryGet(name, out var actual);

        Assert.False(found);
        Assert.Null(actual);
    }

    #endregion

    #region Names Tests

    [Fact]
    public void Names_Always_ListsTheNameOfEachRegisteredDescriptor()
    {
        IRateLimitDescriptorCatalog catalog = CreateCatalog(
            [CreateDescriptor("first")],
            [CreateDescriptor("second", stage: "other_stage")]
        );

        Assert.Equal(["first", "second"], catalog.Names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Names_WhenNoDescriptorIsRegistered_IsEmpty()
    {
        IRateLimitDescriptorCatalog catalog = CreateCatalog();

        Assert.Empty(catalog.Names);
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_WhenADescriptorIsNull_Throws()
    {
        RateLimitDescriptor[] descriptors = [null!];

        var exception = Assert.Throws<InvalidOperationException>(() => CreateCatalog(descriptors));

        Assert.Contains("null descriptor", exception.Message);
    }

    [Fact]
    public void Constructor_WhenTwoDescriptorsShareAName_Throws()
    {
        var first = CreateDescriptor("shared");
        var second = CreateDescriptor("shared", order: 1);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CreateCatalog([first], [second])
        );

        Assert.Contains("'shared'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenADescriptorNamesNoSurface_Throws()
    {
        var descriptor = CreateDescriptor("nowhere", surfaces: []);

        var exception = Assert.Throws<InvalidOperationException>(() => CreateCatalog([descriptor]));

        Assert.Contains("'nowhere'", exception.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-60)]
    public void Constructor_WhenTheWindowIsNotPositive_Throws(int seconds)
    {
        var descriptor = CreateDescriptor("window", window: TimeSpan.FromSeconds(seconds));

        var exception = Assert.Throws<InvalidOperationException>(() => CreateCatalog([descriptor]));

        Assert.Contains("'window'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenTheDefaultLimitIsBelowOne_Throws()
    {
        var descriptor = CreateDescriptor("zero", defaultLimit: 0);

        var exception = Assert.Throws<InvalidOperationException>(() => CreateCatalog([descriptor]));

        Assert.Contains("'zero'", exception.Message);
    }

    #endregion

    private sealed class StaticDataSource<T>(IEnumerable<T> items) : ICollectionDataSource<T>
    {
        public IEnumerable<T> Collection { get; } = [.. items];

        public IChangeToken GetChangeToken() => NullChangeToken.Singleton;
    }
}
