// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Contexts;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class DefaultInteractivePasswordConfirmerTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<OpenIdContext> MockContext { get; }

    public DefaultInteractivePasswordConfirmerTests()
    {
        MockContext = MockRepository.Create<OpenIdContext>();
    }

    public void Dispose() => MockRepository.Verify();

    #region ConfirmPasswordAsync Tests

    [Fact]
    public async Task ConfirmPasswordAsync_Always_ConfirmsNothing()
    {
        var confirmer = new DefaultInteractivePasswordConfirmer();
        var principal = new ClaimsPrincipal();
        using var password = Secret.Create("password".AsSpan());

        var isConfirmed = await confirmer.ConfirmPasswordAsync(
            MockContext.Object,
            principal,
            password,
            CancellationToken.None
        );

        Assert.False(isConfirmed);
    }

    #endregion
}
