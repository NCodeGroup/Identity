// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Coordination;
using NCode.Identity.OpenId.Core.Tests;
using NCode.Identity.OpenId.SecretProtection;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Options;
using NCode.Identity.Secrets.Persistence.Protection;
using Xunit;

namespace NCode.Identity.OpenId.Core.SecretProtection;

public sealed class MasterKeyChangeAnnouncerTests : BaseTests
{
    private static SecretOwner Owner { get; } = SecretOwner.ForTenant("acme");

    private Mock<IChangeNotifier> MockChangeNotifier { get; }
    private Mock<IJobDispatcher> Dispatcher { get; }

    public MasterKeyChangeAnnouncerTests()
    {
        MockChangeNotifier = CreateStrictMock<IChangeNotifier>();
        Dispatcher = CreateStrictMock<IJobDispatcher>();
    }

    private MasterKeyChangeAnnouncer CreateAnnouncer() =>
        new(
            MockChangeNotifier.Object,
            Dispatcher.Object,
            Microsoft.Extensions.Options.Options.Create(
                new SecretProtectionOptions
                {
                    MasterKeys = new MasterKeyOptions { RefreshInterval = TimeSpan.FromMinutes(5) },
                }
            )
        );

    private static MasterKeyInfo Info(int version, DateTimeOffset? retiredWhen = null) =>
        new(
            Guid.NewGuid(),
            Owner,
            version,
            DateTimeOffset.UnixEpoch,
            retiredWhen,
            "local",
            "root",
            null
        );

    #region RotatedAsync Tests

    [Fact]
    public async Task Rotated_NotifiesTheOwnerAndDispatchesNoJob()
    {
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync("master-key-changed", "tenant:acme", It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateAnnouncer()
            .RotatedAsync(
                new MasterKeyRotation(Owner, Info(2), Info(1, DateTimeOffset.UnixEpoch)),
                CancellationToken.None
            );

        Assert.Empty(Dispatcher.Invocations);
    }

    [Fact]
    public async Task Rotated_WithoutARetiredKey_NotifiesOnly()
    {
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync("master-key-changed", "tenant:acme", It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateAnnouncer()
            .RotatedAsync(new MasterKeyRotation(Owner, Info(1), null), CancellationToken.None);

        Assert.Empty(Dispatcher.Invocations);
    }

    #endregion

    #region EnlistAsync Tests

    [Fact]
    public async Task Enlist_DispatchesADelayedRewrapJobInTheUnitOfWorkThatStoresTheSuccessor()
    {
        var unitOfWork = CreateStrictMock<IStoreManager>().Object;
        DispatchOptions? options = null;
        MasterKeyRewrapJob? job = null;
        Dispatcher
            .Setup(x =>
                x.DispatchAsync(
                    unitOfWork,
                    It.IsAny<MasterKeyRewrapJob>(),
                    It.IsAny<DispatchOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<IStoreManager, MasterKeyRewrapJob, DispatchOptions?, CancellationToken>(
                (_, j, o, _) =>
                {
                    job = j;
                    options = o;
                }
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());

        await CreateAnnouncer()
            .EnlistAsync(
                unitOfWork,
                new MasterKeyRotation(Owner, Info(2), Info(1, DateTimeOffset.UnixEpoch)),
                CancellationToken.None
            );

        Assert.Equal("tenant", job?.OwnerType);
        Assert.Equal("acme", job?.OwnerId);
        Assert.Equal(TimeSpan.FromMinutes(10), options?.Delay);
        Assert.Equal(5, options?.MaxAttempts);
    }

    [Fact]
    public async Task Enlist_WithoutARetiredKey_DispatchesNoJob()
    {
        var unitOfWork = CreateStrictMock<IStoreManager>().Object;

        await CreateAnnouncer()
            .EnlistAsync(
                unitOfWork,
                new MasterKeyRotation(Owner, Info(1), null),
                CancellationToken.None
            );

        Assert.Empty(Dispatcher.Invocations);
    }

    #endregion

    #region DestroyedAsync Tests

    [Fact]
    public async Task Destroyed_NotifiesTheOwner()
    {
        MockChangeNotifier
            .Setup(x =>
                x.PublishAsync("master-key-changed", "tenant:acme", It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateAnnouncer()
            .DestroyedAsync(Info(1, DateTimeOffset.UnixEpoch), CancellationToken.None);
    }

    #endregion
}
