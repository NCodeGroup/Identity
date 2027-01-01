// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Contexts;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class DefaultInteractivePasswordConfirmerTests
{
    #region ConfirmPasswordAsync Tests

    [Fact]
    public async Task ConfirmPasswordAsync_Always_ConfirmsNothing()
    {
        var confirmer = new DefaultInteractivePasswordConfirmer();
        using var password = Secret.Create("password".AsSpan());

        Assert.False(
            await confirmer.ConfirmPasswordAsync(
                new Mock<OpenIdContext>(MockBehavior.Strict).Object,
                new ClaimsPrincipal(),
                password,
                CancellationToken.None
            )
        );
    }

    #endregion
}
