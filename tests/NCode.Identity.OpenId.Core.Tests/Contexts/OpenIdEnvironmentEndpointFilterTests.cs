// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Moq;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Contexts;

public sealed class OpenIdEnvironmentEndpointFilterTests : BaseTests
{
    private const string TenantId = "tenant-1";

    private Mock<IAmbientTenantAccessor> MockAmbientTenantAccessor { get; }
    private DefaultHttpContext HttpContext { get; } = new();
    private OpenIdEnvironmentEndpointFilter Filter { get; }

    public OpenIdEnvironmentEndpointFilterTests()
    {
        MockAmbientTenantAccessor = CreateStrictMock<IAmbientTenantAccessor>();
        Filter = new OpenIdEnvironmentEndpointFilter(MockAmbientTenantAccessor.Object);
    }

    #region InvokeAsync Tests

    [Fact]
    public async Task InvokeAsync_WhenTheGatePublishedTheContext_RunsTheEndpointInsideTheTenantsAmbientScope()
    {
        var expected = new object();
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns(TenantId).Verifiable();
        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        var mockFeature = CreateStrictMock<IOpenIdContextFeature>();
        mockFeature.Setup(x => x.OpenIdContext).Returns(mockContext.Object).Verifiable();
        HttpContext.Features.Set(mockFeature.Object);
        var mockScope = CreateStrictMock<IDisposable>();
        mockScope.Setup(x => x.Dispose()).Verifiable();
        MockAmbientTenantAccessor
            .Setup(x => x.BeginScope(TenantId))
            .Returns(mockScope.Object)
            .Verifiable();
        var scopeOpenWhileRunning = false;

        var result = await Filter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(HttpContext),
            _ =>
            {
                MockAmbientTenantAccessor.Verify(x => x.BeginScope(TenantId), Times.Once);
                mockScope.Verify(x => x.Dispose(), Times.Never);
                scopeOpenWhileRunning = true;
                return ValueTask.FromResult<object?>(expected);
            }
        );

        Assert.Same(expected, result);
        Assert.True(scopeOpenWhileRunning);
        mockScope.Verify(x => x.Dispose(), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_WithoutAnOpenIdContext_RunsTheEndpointWithoutAScope()
    {
        var expected = new object();

        var result = await Filter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(HttpContext),
            _ => ValueTask.FromResult<object?>(expected)
        );

        Assert.Same(expected, result);
    }

    #endregion
}
