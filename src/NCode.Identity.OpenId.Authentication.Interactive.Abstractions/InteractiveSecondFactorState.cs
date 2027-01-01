// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes what a second-factor kind holds for an account and whether the end user can complete it now.
/// </summary>
// See ADR-1566.
[PublicAPI]
public sealed class InteractiveSecondFactorState
{
    /// <summary>
    /// Gets the state of a kind that holds no credential for the account.
    /// </summary>
    public static InteractiveSecondFactorState None { get; } = new(false, false);

    /// <summary>
    /// Creates the state of a kind.
    /// </summary>
    /// <param name="holdsCredential">Whether the kind holds a credential for the account.</param>
    /// <param name="canComplete">Whether the end user can complete the kind now.</param>
    /// <returns>The <see cref="InteractiveSecondFactorState"/> that carries the facts.</returns>
    public static InteractiveSecondFactorState Create(bool holdsCredential, bool canComplete) =>
        new(holdsCredential, canComplete);

    /// <summary>
    /// Initializes a new instance of the <see cref="InteractiveSecondFactorState"/> class. <see cref="None"/> passes
    /// neither fact, and <see cref="Create"/> passes the facts its caller gives.
    /// </summary>
    /// <param name="holdsCredential">Whether the kind holds a credential for the account.</param>
    /// <param name="canComplete">Whether the end user can complete the kind now.</param>
    private InteractiveSecondFactorState(bool holdsCredential, bool canComplete)
    {
        HoldsCredential = holdsCredential;
        CanComplete = canComplete;
    }

    /// <summary>
    /// Gets a value indicating whether the kind holds a credential for the account.
    /// </summary>
    public bool HoldsCredential { get; }

    /// <summary>
    /// Gets a value indicating whether the end user can complete the kind now.
    /// </summary>
    public bool CanComplete { get; }
}
