// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Identity.OpenId.Contexts;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class DefaultInteractiveSecondFactorManagerTests
{
    private static OpenIdContext Context { get; } =
        new Mock<OpenIdContext>(MockBehavior.Strict).Object;

    private static ClaimsPrincipal Principal { get; } = new();

    private DefaultInteractiveSecondFactorManager Manager { get; } = new();

    #region ListOrDefaultAsync Tests

    [Fact]
    public async Task ListOrDefaultAsync_Always_ReportsThatNoneAreSupported()
    {
        Assert.Null(await Manager.ListOrDefaultAsync(Context, Principal, CancellationToken.None));
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_Always_RemovesNothing()
    {
        Assert.False(
            await Manager.RemoveAsync(
                Context,
                Principal,
                "credential-1",
                TestLocales.Xx,
                CancellationToken.None
            )
        );
    }

    #endregion
}
