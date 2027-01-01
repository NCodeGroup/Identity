// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Identity.OpenId.Contexts;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class DefaultInteractiveSecondFactorManagerTests : IDisposable
{
    private static ClaimsPrincipal Principal { get; } = new();

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<OpenIdContext> MockContext { get; }
    private DefaultInteractiveSecondFactorManager Manager { get; } = new();

    public DefaultInteractiveSecondFactorManagerTests()
    {
        MockContext = MockRepository.Create<OpenIdContext>();
    }

    public void Dispose() => MockRepository.Verify();

    #region CanHoldAsync Tests

    [Fact]
    public async Task CanHoldAsync_Always_ReportsThatNoneAreSupported()
    {
        var canHold = await Manager.CanHoldAsync(
            MockContext.Object,
            Principal,
            CancellationToken.None
        );

        Assert.False(canHold);
    }

    #endregion

    #region ListOrDefaultAsync Tests

    [Fact]
    public async Task ListOrDefaultAsync_Always_ReportsThatNoneAreSupported()
    {
        var credentials = await Manager.ListOrDefaultAsync(
            MockContext.Object,
            Principal,
            CancellationToken.None
        );

        Assert.Null(credentials);
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_Always_RemovesNothing()
    {
        var isRemoved = await Manager.RemoveAsync(
            MockContext.Object,
            Principal,
            "credential-1",
            TestLocales.Xx,
            CancellationToken.None
        );

        Assert.False(isRemoved);
    }

    #endregion
}
