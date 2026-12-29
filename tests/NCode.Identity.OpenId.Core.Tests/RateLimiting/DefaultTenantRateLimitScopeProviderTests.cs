// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

public sealed class DefaultTenantRateLimitScopeProviderTests : BaseTests
{
    private Mock<ITenantRateLimiter> MockRateLimiter { get; }

    private DefaultTenantRateLimitScopeProvider Provider { get; }

    public DefaultTenantRateLimitScopeProviderTests()
    {
        MockRateLimiter = CreateStrictMock<ITenantRateLimiter>();
        Provider = new DefaultTenantRateLimitScopeProvider(MockRateLimiter.Object);
    }

    #region GetScope Tests

    [Fact]
    public void GetScope_Always_ReturnsTheTenantScopeWithoutAClient()
    {
        var openIdContext = CreateStrictMock<OpenIdContext>().Object;
        var scope = CreateStrictMock<RateLimitScope>().Object;
        MockRateLimiter.Setup(x => x.CreateScope(openIdContext, null)).Returns(scope).Verifiable();

        var result = Provider.GetScope(openIdContext);

        Assert.Same(scope, result);
    }

    [Fact]
    public void GetScope_WithoutAnOpenIdContext_Throws()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => Provider.GetScope(null!));

        Assert.Equal("openIdContext", exception.ParamName);
    }

    #endregion
}
