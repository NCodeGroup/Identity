// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.Mail.Tests;

public class UnconfiguredMailTransportTests : BaseTests
{
    private sealed class HostMailTransport : IMailTransport
    {
        public ValueTask DeliverAsync(MailMessage message, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    #region IsConfigured Property Tests

    [Fact]
    public void IsConfigured_StandInTransport_IsFalse()
    {
        IMailTransport transport = new UnconfiguredMailTransport();

        Assert.False(transport.IsConfigured);
    }

    [Fact]
    public void IsConfigured_TransportOfAHost_IsTrue()
    {
        IMailTransport transport = new HostMailTransport();

        Assert.True(transport.IsConfigured);
    }

    #endregion

    #region DeliverAsync Tests

    [Fact]
    public async Task DeliverAsync_Always_ThrowsNamingTheMissingTransport()
    {
        var transport = new UnconfiguredMailTransport();
        await using var message = new MailMessage
        {
            To = [new MailAddress("user@example.com")],
            Subject = "Subject",
            TextBody = new StreamMailContent(
                new MemoryStream("Body"u8.ToArray()),
                "text/plain",
                "utf-8"
            ),
        };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await transport.DeliverAsync(message, CancellationToken.None)
        );

        Assert.Contains("No mail transport is registered", exception.Message);
        Assert.Contains("AddSmtpMailTransport", exception.Message);
    }

    #endregion
}
