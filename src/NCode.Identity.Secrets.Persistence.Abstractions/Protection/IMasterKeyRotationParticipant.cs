// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Secrets.Persistence.Protection;

/// <summary>
/// Takes part in the unit of work that stores the successor of a rotated master key, so the work that must follow the
/// rotation, such as the rewrap of the values the retired key protects, commits with the successor or not at all.
/// </summary>
/// <remarks>
/// The manager calls every registered participant after it adds the successor and before it saves, on the token of the
/// save. A participant that fails fails the rotation: the successor is not stored, and the retired key is active again.
/// </remarks>
// See ADR-1407 and ADR-1558.
[PublicAPI]
public interface IMasterKeyRotationParticipant
{
    /// <summary>
    /// Adds the work that follows a rotation to the unit of work that stores its successor.
    /// </summary>
    /// <param name="unitOfWork">The <see cref="IStoreManager"/> that stores the successor.</param>
    /// <param name="rotation">The rotation as the unit of work stores it.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    ValueTask EnlistAsync(
        IStoreManager unitOfWork,
        MasterKeyRotation rotation,
        CancellationToken cancellationToken
    );
}
