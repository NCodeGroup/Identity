// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Core.Tests;
using NCode.Identity.OpenId.SecretProtection;
using NCode.Identity.Secrets.Persistence.Protection;
using Xunit;

namespace NCode.Identity.OpenId.Core.SecretProtection;

public sealed class MasterKeyChangeNotificationHandlerTests : BaseTests
{
    private Mock<ISecretProtectorProvider> Provider { get; }
    private MasterKeyChangeNotificationHandler Handler { get; }

    public MasterKeyChangeNotificationHandlerTests()
    {
        Provider = CreateStrictMock<ISecretProtectorProvider>();
        Handler = new MasterKeyChangeNotificationHandler(Provider.Object);
    }

    #region Topic Tests

    [Fact]
    public void Topic_IsTheMasterKeyTopic()
    {
        Assert.Equal("master-key-changed", Handler.Topic);
    }

    #endregion

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_EvictsTheAnnouncedOwner()
    {
        Provider.Setup(x => x.Evict(SecretOwner.ForTenant("acme"))).Verifiable();

        await Handler.HandleAsync("tenant:acme", CancellationToken.None);
    }

    [Theory]
    [InlineData("")]
    [InlineData("acme")]
    [InlineData(":acme")]
    public async Task HandleAsync_AMessageThatNamesNoOwner_EvictsNothing(string message)
    {
        await Handler.HandleAsync(message, CancellationToken.None);

        Assert.Empty(Provider.Invocations);
    }

    #endregion

    #region HandleResyncAsync Tests

    [Fact]
    public async Task HandleResyncAsync_EvictsEveryOwner()
    {
        Provider.Setup(x => x.EvictAll()).Verifiable();

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    #endregion
}
