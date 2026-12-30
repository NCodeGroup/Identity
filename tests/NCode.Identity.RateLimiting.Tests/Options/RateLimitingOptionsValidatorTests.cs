// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.RateLimiting.Options;
using NCode.LiveCollections.DataSources;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests.Options;

public sealed class RateLimitingOptionsValidatorTests : BaseTests
{
    private const string HostSurface = "api";

    #region Scaffolding

    private static RateLimitDescriptor CreateDescriptor(string name, params string[] surfaces) =>
        new()
        {
            Name = name,
            Surfaces = [.. surfaces],
            Stage = RateLimitStages.Request,
            Window = TimeSpan.FromMinutes(1),
            PartitionValueSelector = static _ => string.Empty,
        };

    private static RateLimitingOptionsValidator CreateValidator(
        IEnumerable<RateLimitDescriptor> descriptors,
        params string[] hostSurfaces
    )
    {
        var dataSource = new StaticCollectionDataSource<RateLimitDescriptor>([.. descriptors]);
        var catalog = new DefaultRateLimitDescriptorCatalog([dataSource]);
        var surfaces = hostSurfaces.Select(static name => new HostRateLimitSurface { Name = name });
        return new RateLimitingOptionsValidator(catalog, surfaces);
    }

    private static RateLimitingOptions CreateOptions(string name, int limit) =>
        new() { Limits = { [name] = limit } };

    #endregion

    #region Validate Tests

    [Fact]
    public void Validate_WhenNoLimitIsSet_Succeeds()
    {
        var validator = CreateValidator([], HostSurface);

        var result = validator.Validate(null, new RateLimitingOptions());

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenEachLimitNamesARateLimitOfAHostSurfaceAndIsAtLeastOne_Succeeds()
    {
        var validator = CreateValidator(
            [CreateDescriptor("api_address", HostSurface)],
            HostSurface
        );
        var options = CreateOptions("api_address", 1);

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenTheRateLimitCountsAHostSurfaceBesideAnother_Succeeds()
    {
        var validator = CreateValidator(
            [CreateDescriptor("shared", "openid", HostSurface)],
            HostSurface
        );
        var options = CreateOptions("shared", 10);

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenALimitNamesNoRegisteredDescriptor_FailsNamingItsKeyAndTheSortedRegisteredNames()
    {
        var validator = CreateValidator(
            [
                CreateDescriptor("api_principal", HostSurface),
                CreateDescriptor("api_address", HostSurface),
            ],
            HostSurface
        );
        var options = CreateOptions("api_adress", 10);

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Equal(
            "'RateLimiting:Limits:api_adress' names no registered rate limit; the registered rate limits are api_address, api_principal.",
            failure
        );
    }

    [Fact]
    public void Validate_WhenALimitIsSetAndNoDescriptorIsRegistered_FailsSayingNoneIsRegistered()
    {
        var validator = CreateValidator([], HostSurface);
        var options = CreateOptions("misspelled", 10);

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Equal(
            "'RateLimiting:Limits:misspelled' names no registered rate limit; no rate limit is registered.",
            failure
        );
    }

    [Fact]
    public void Validate_WhenALimitNamesARateLimitOfNoHostSurface_FailsNamingItsSurfacesAndTheHostSurfaces()
    {
        var validator = CreateValidator(
            [CreateDescriptor("address", "openid", "interactive-authentication")],
            "setup",
            HostSurface
        );
        var options = CreateOptions("address", 10);

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Equal(
            "'RateLimiting:Limits:address' names a rate limit of the surfaces interactive-authentication, openid, which the host scope does not judge; the host scope judges the surfaces api, setup.",
            failure
        );
    }

    [Fact]
    public void Validate_WhenALimitNamesARateLimitAndNoHostSurfaceIsRegistered_FailsSayingNoneIsRegistered()
    {
        var validator = CreateValidator([CreateDescriptor("address", "openid")]);
        var options = CreateOptions("address", 10);

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Equal(
            "'RateLimiting:Limits:address' names a rate limit of the surfaces openid, which the host scope does not judge; no surface is registered for the host scope.",
            failure
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_WhenALimitIsBelowOne_FailsNamingItsKey(int limit)
    {
        var validator = CreateValidator([CreateDescriptor("limit", HostSurface)], HostSurface);
        var options = CreateOptions("limit", limit);

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Equal($"'RateLimiting:Limits:limit' must be at least 1; it is {limit}.", failure);
    }

    [Fact]
    public void Validate_WhenTheOptionsAreNull_Throws()
    {
        var validator = CreateValidator([], HostSurface);

        Assert.Throws<ArgumentNullException>(() => validator.Validate(null, null!));
    }

    #endregion
}
