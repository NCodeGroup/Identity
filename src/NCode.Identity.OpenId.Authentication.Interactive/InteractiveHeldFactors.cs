// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes the second factors an account holds.
/// </summary>
/// <param name="HoldsAuthenticator">Whether the account holds a credential of a standalone kind, which protects the
/// account by itself.</param>
/// <param name="Completable">The kinds that raise the authentication context and that the end user can complete now, in
/// the catalog's order; empty when the account holds no authenticator.</param>
// See ADR-1566.
internal readonly record struct InteractiveHeldFactors(
    bool HoldsAuthenticator,
    IReadOnlyList<IInteractiveSecondFactor> Completable
);
