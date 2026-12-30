// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Coordination;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Options;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.SecretProtection;

/// <summary>
/// Tells every replica that the master keys of an owner changed, and schedules the rewrap of the values the retired key
/// protects in the unit of work that stores the rotation's successor.
/// </summary>
/// <remarks>
/// The rewrap job is delayed by twice the refresh interval, by which time every replica has reloaded the owner's keys
/// whether or not it received the notification. It commits with the successor or not at all, and the maintenance pass
/// catches up anything it leaves.
/// </remarks>
// See ADR-1407 and ADR-1558.
internal sealed class MasterKeyChangeAnnouncer(
    IChangeNotifier changeNotifier,
    IJobDispatcher jobDispatcher,
    IOptions<SecretProtectionOptions> options
) : IMasterKeyChangeObserver, IMasterKeyRotationParticipant
{
    private const int RewrapMaxAttempts = 5;

    private IChangeNotifier ChangeNotifier { get; } = changeNotifier;

    private IJobDispatcher JobDispatcher { get; } = jobDispatcher;

    private IOptions<SecretProtectionOptions> Options { get; } = options;

    /// <inheritdoc />
    public async ValueTask RotatedAsync(
        MasterKeyRotation rotation,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(rotation);

        var ownerName = rotation.Owner.ToString();
        await ChangeNotifier.PublishAsync(
            MasterKeyChangeNotification.TopicName,
            ownerName,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask EnlistAsync(
        IStoreManager unitOfWork,
        MasterKeyRotation rotation,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(rotation);

        if (rotation.RetiredKey is null)
            return;

        var rewrapJob = new MasterKeyRewrapJob
        {
            OwnerType = rotation.Owner.OwnerType,
            OwnerId = rotation.Owner.OwnerId,
        };
        var dispatchOptions = new DispatchOptions
        {
            Delay = Options.Value.MasterKeys.RefreshInterval * 2,
            MaxAttempts = RewrapMaxAttempts,
        };
        await JobDispatcher.DispatchAsync(
            unitOfWork,
            rewrapJob,
            dispatchOptions,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public ValueTask DestroyedAsync(MasterKeyInfo destroyed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destroyed);

        var destroyedOwnerName = destroyed.Owner.ToString();
        return ChangeNotifier.PublishAsync(
            MasterKeyChangeNotification.TopicName,
            destroyedOwnerName,
            cancellationToken
        );
    }
}
