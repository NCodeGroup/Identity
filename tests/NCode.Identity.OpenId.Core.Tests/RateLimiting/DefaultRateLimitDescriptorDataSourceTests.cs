// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

public sealed class DefaultRateLimitDescriptorDataSourceTests : BaseTests
{
    private const string ClientId = "client-1";

    private static DefaultRateLimitDescriptorDataSource CreateDataSource() => new();

    private static RateLimitDescriptor GetDescriptor(string name) =>
        Assert.Single(CreateDataSource().Collection, descriptor => descriptor.Name == name);

    private static RateLimitContext CreateContext(
        HttpContext? httpContext = null,
        OpenIdClient? client = null
    ) =>
        new()
        {
            HttpContext = httpContext ?? new DefaultHttpContext(),
            Surface = OpenIdRateLimitSurfaces.OpenId,
            Subject = client,
        };

    private static RateLimitContext CreateAddressContext(string? remoteAddress)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = remoteAddress is null
            ? null
            : IPAddress.Parse(remoteAddress);
        return CreateContext(httpContext);
    }

    private static RateLimitContext CreateMeteredContext(bool isMetered)
    {
        var metadata = new DefaultOpenIdEndpointMeteredMetadata { IsMetered = isMetered };
        var endpointMetadata = new EndpointMetadataCollection(metadata);
        var endpoint = new Endpoint(null, endpointMetadata, "endpoint");
        var httpContext = new DefaultHttpContext();
        httpContext.SetEndpoint(endpoint);
        return CreateContext(httpContext);
    }

    private static void AssertDescriptor(
        RateLimitDescriptor actual,
        string[] surfaces,
        string stage,
        int order,
        TimeSpan window,
        bool isSliding
    )
    {
        Assert.Equal(surfaces, actual.Surfaces);
        Assert.Equal(stage, actual.Stage);
        Assert.Equal(order, actual.Order);
        Assert.Equal(window, actual.Window);
        Assert.Equal(isSliding, actual.IsSliding);
        Assert.Null(actual.DefaultLimit);
    }

    #region Collection Property Tests

    [Fact]
    public void Collection_DescribesTheBuiltInLimits()
    {
        var dataSource = CreateDataSource();

        var descriptors = dataSource.Collection.ToList();

        Assert.Equal(
            [
                RateLimitPartitions.Address,
                RateLimitPartitions.Tenant,
                RateLimitPartitions.DailyRequests,
                RateLimitPartitions.Client,
                RateLimitPartitions.DailyTokenRequests,
            ],
            descriptors.Select(descriptor => descriptor.Name)
        );
        AssertDescriptor(
            descriptors[0],
            surfaces:
            [
                OpenIdRateLimitSurfaces.OpenId,
                OpenIdRateLimitSurfaces.InteractiveAuthentication,
            ],
            stage: RateLimitStages.Request,
            order: 100,
            window: TimeSpan.FromMinutes(1),
            isSliding: true
        );
        AssertDescriptor(
            descriptors[1],
            surfaces:
            [
                OpenIdRateLimitSurfaces.OpenId,
                OpenIdRateLimitSurfaces.InteractiveAuthentication,
            ],
            stage: RateLimitStages.Request,
            order: 200,
            window: TimeSpan.FromMinutes(1),
            isSliding: true
        );
        AssertDescriptor(
            descriptors[2],
            surfaces: [OpenIdRateLimitSurfaces.OpenId],
            stage: RateLimitStages.Request,
            order: 300,
            window: TimeSpan.FromDays(1),
            isSliding: false
        );
        AssertDescriptor(
            descriptors[3],
            surfaces: [OpenIdRateLimitSurfaces.OpenId],
            stage: OpenIdRateLimitStages.ClientAuthentication,
            order: 100,
            window: TimeSpan.FromMinutes(1),
            isSliding: true
        );
        AssertDescriptor(
            descriptors[4],
            surfaces: [OpenIdRateLimitSurfaces.OpenId],
            stage: OpenIdRateLimitStages.TokenRequest,
            order: 100,
            window: TimeSpan.FromDays(1),
            isSliding: false
        );
        var context = CreateContext();
        var tenantPartition = descriptors[1].PartitionValueSelector(context);
        var dailyRequestsPartition = descriptors[2].PartitionValueSelector(context);
        var dailyTokenRequestsPartition = descriptors[4].PartitionValueSelector(context);
        Assert.Equal(string.Empty, tenantPartition);
        Assert.Equal(string.Empty, dailyRequestsPartition);
        Assert.Equal(string.Empty, dailyTokenRequestsPartition);
    }

    [Fact]
    public void Collection_AddressSelector_CountsAnIPv6AddressByItsSlash64()
    {
        var descriptor = GetDescriptor(RateLimitPartitions.Address);
        var context = CreateAddressContext("2001:db8:1:2:3:4:5:6");

        var actual = descriptor.PartitionValueSelector(context);

        Assert.Equal("2001:db8:1:2::/64", actual);
    }

    [Fact]
    public void Collection_AddressSelector_CountsAnIPv4MappedAddressAsIPv4()
    {
        var descriptor = GetDescriptor(RateLimitPartitions.Address);
        var context = CreateAddressContext("::ffff:192.0.2.1");

        var actual = descriptor.PartitionValueSelector(context);

        Assert.Equal("192.0.2.1", actual);
    }

    [Fact]
    public void Collection_AddressSelector_WithoutARemoteAddress_ReturnsNull()
    {
        var descriptor = GetDescriptor(RateLimitPartitions.Address);
        var context = CreateAddressContext(remoteAddress: null);

        var actual = descriptor.PartitionValueSelector(context);

        Assert.Null(actual);
    }

    [Fact]
    public void Collection_ClientSelector_ReturnsTheClientId()
    {
        var descriptor = GetDescriptor(RateLimitPartitions.Client);
        var mockClient = CreateStrictMock<OpenIdClient>();
        mockClient.Setup(x => x.ClientId).Returns(ClientId).Verifiable();
        var context = CreateContext(client: mockClient.Object);

        var actual = descriptor.PartitionValueSelector(context);

        Assert.Equal(ClientId, actual);
    }

    [Fact]
    public void Collection_ClientSelector_WithoutAClient_ReturnsNull()
    {
        var descriptor = GetDescriptor(RateLimitPartitions.Client);
        var context = CreateContext();

        var actual = descriptor.PartitionValueSelector(context);

        Assert.Null(actual);
    }

    [Fact]
    public void Collection_DailyRequestsSelector_WhenTheEndpointIsMetered_CountsTheRequest()
    {
        var descriptor = GetDescriptor(RateLimitPartitions.DailyRequests);
        var context = CreateMeteredContext(isMetered: true);

        var actual = descriptor.PartitionValueSelector(context);

        Assert.Equal(string.Empty, actual);
    }

    [Fact]
    public void Collection_DailyRequestsSelector_WhenTheEndpointIsNotMetered_ReturnsNull()
    {
        var descriptor = GetDescriptor(RateLimitPartitions.DailyRequests);
        var context = CreateMeteredContext(isMetered: false);

        var actual = descriptor.PartitionValueSelector(context);

        Assert.Null(actual);
    }

    #endregion
}
