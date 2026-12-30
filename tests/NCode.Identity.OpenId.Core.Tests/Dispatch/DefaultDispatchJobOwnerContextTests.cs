// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Dispatch;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Dispatch;

public class DefaultDispatchJobOwnerContextTests : BaseTests
{
    private const string TenantId = "t1";

    private DefaultAmbientTenantAccessor Accessor { get; } = new();
    private DefaultDispatchJobOwnerContext OwnerContext { get; }

    public DefaultDispatchJobOwnerContextTests()
    {
        OwnerContext = new DefaultDispatchJobOwnerContext(Accessor);
    }

    #region CurrentTenantId Tests

    [Fact]
    public void CurrentTenantId_WhenScoped_ReturnsTheTenant()
    {
        using var scope = Accessor.BeginScope(TenantId);

        Assert.Equal(TenantId, OwnerContext.CurrentTenantId);
    }

    [Fact]
    public void CurrentTenantId_WhenUnscoped_ReturnsNull()
    {
        Assert.Null(OwnerContext.CurrentTenantId);
    }

    #endregion

    #region BeginScope Tests

    [Fact]
    public void BeginScope_WithATenant_ScopesUntilDisposed()
    {
        var scope = OwnerContext.BeginScope(TenantId);

        Assert.True(Accessor.IsScoped);
        Assert.Equal(TenantId, Accessor.TenantId);

        scope.Dispose();

        Assert.False(Accessor.IsScoped);
    }

    [Fact]
    public void BeginScope_WithNull_LeavesTheAccessorUnscoped()
    {
        using var scope = OwnerContext.BeginScope(null);

        Assert.False(Accessor.IsScoped);
        Assert.Null(OwnerContext.CurrentTenantId);
    }

    #endregion
}
