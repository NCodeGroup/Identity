// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.SecondFactorNotices;

public sealed class LocalAccountNoticeMailComposerTests
{
    #region ComposeAsync Tests

    [Fact]
    public async Task ComposeAsync_Always_ComposesAPlainTextMail()
    {
        var composer = new LocalAccountNoticeMailComposer();
        var model = new LocalAccountNoticeMail(
            "user@example.com",
            "Acme",
            "The subject",
            "Votre second facteur a été ajouté."
        );

        await using var message = await composer.ComposeAsync(model, CancellationToken.None);

        Assert.Equal("local-account-notice", composer.ModelName);
        Assert.Equal("user@example.com", Assert.Single(message.To).Address);
        Assert.Equal("Acme", message.FromDisplayName);
        Assert.Equal("The subject", message.Subject);
        Assert.NotNull(message.TextBody);
        Assert.Equal("text/plain", message.TextBody.MediaType);
        Assert.Equal("utf-8", message.TextBody.Charset);
        var stream = await message.TextBody.ReadAsStreamAsync(CancellationToken.None);
        using var reader = new StreamReader(stream, SecureEncoding.UTF8, leaveOpen: true);
        Assert.Equal("Votre second facteur a été ajouté.", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task ComposeAsync_BodyWithALoneSurrogate_Throws()
    {
        var composer = new LocalAccountNoticeMailComposer();
        var model = new LocalAccountNoticeMail("user@example.com", null, "The subject", "\uD800");

        await Assert.ThrowsAsync<EncoderFallbackException>(async () =>
            await composer.ComposeAsync(model, CancellationToken.None)
        );
    }

    #endregion

    #region ToString Tests

    [Fact]
    public void ToString_Always_LeavesOutTheAddress()
    {
        var model = new LocalAccountNoticeMail("user@example.com", null, "The subject", "Body");

        var text = model.ToString();

        Assert.Contains("The subject", text, StringComparison.Ordinal);
        Assert.DoesNotContain("user@example.com", text, StringComparison.Ordinal);
    }

    #endregion
}
