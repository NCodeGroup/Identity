// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Platform;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Platform;

public class PlatformSettingsChangeNotificationHandlerTests : BaseTests
{
    private Mock<IMaterializedPlatformRegistry> MockRegistry { get; }
    private PlatformSettingsChangeNotificationHandler Handler { get; }

    public PlatformSettingsChangeNotificationHandlerTests()
    {
        MockRegistry = CreateStrictMock<IMaterializedPlatformRegistry>();
        Handler = new PlatformSettingsChangeNotificationHandler(MockRegistry.Object);
    }

    #region Topic Tests

    [Fact]
    public void Topic_IsThePlatformSettingsChangedTopic()
    {
        Assert.Equal("platform-settings-changed", Handler.Topic);
        Assert.Equal(PlatformSettingsChangeNotificationHandler.TopicName, Handler.Topic);
    }

    #endregion

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_RefreshesThePlatformSettings()
    {
        using var cts = new CancellationTokenSource();
        var cancellationToken = cts.Token;
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(cancellationToken))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(OpenIdConstants.PlatformResourceId, cancellationToken);
    }

    #endregion

    #region HandleResyncAsync Tests

    [Fact]
    public async Task HandleResyncAsync_RefreshesThePlatformSettings()
    {
        using var cts = new CancellationTokenSource();
        var cancellationToken = cts.Token;
        MockRegistry
            .Setup(x => x.RefreshSettingsAsync(cancellationToken))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleResyncAsync(cancellationToken);
    }

    #endregion
}
