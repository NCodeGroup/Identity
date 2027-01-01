// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Client.Http;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests.Http;

public class ProviderTransportsTests : BaseTests
{
    #region IsUpstream Tests

    [Fact]
    public void IsUpstream_WhenTheTransportIsUpstream_ReturnsTrue()
    {
        var result = ProviderTransports.IsUpstream(OpenIdClientTransports.Upstream);

        Assert.True(result);
    }

    [Fact]
    public void IsUpstream_WhenTheTransportIsHost_ReturnsFalse()
    {
        var result = ProviderTransports.IsUpstream(OpenIdClientTransports.Host);

        Assert.False(result);
    }

    #endregion

    #region ThrowIfUnknown Tests

    [Fact]
    public void ThrowIfUnknown_WhenTheTransportIsUnknown_Throws()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            ProviderTransports.ThrowIfUnknown("other", "transport")
        );

        Assert.Equal("transport", exception.ParamName);
    }

    #endregion

    #region GetHttpClientName Tests

    [Fact]
    public void GetHttpClientName_WhenTheTransportIsUpstream_ReturnsTheUpstreamClient()
    {
        var result = ProviderTransports.GetHttpClientName(OpenIdClientTransports.Upstream);

        Assert.Equal(OpenIdClientDefaults.UpstreamHttpClientName, result);
    }

    [Fact]
    public void GetHttpClientName_WhenTheTransportIsHost_ReturnsTheHostClient()
    {
        var result = ProviderTransports.GetHttpClientName(OpenIdClientTransports.Host);

        Assert.Equal(OpenIdClientDefaults.HttpClientName, result);
    }

    #endregion

    #region CreateCacheKey Tests

    [Fact]
    public void CreateCacheKey_WhenTheTransportsDiffer_ReturnsDifferentKeys()
    {
        const string address = "https://op.example.test";

        var host = ProviderTransports.CreateCacheKey(OpenIdClientTransports.Host, address);
        var upstream = ProviderTransports.CreateCacheKey(OpenIdClientTransports.Upstream, address);

        Assert.NotEqual(host, upstream);
    }

    #endregion
}
