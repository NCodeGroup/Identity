// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Accounts.Authentication.Enrollments;

/// <summary>
/// Identifies who a pending second-factor enrollment belongs to. It is part of the key the enrollment is stored under,
/// so another kind, account or session never finds it.
/// </summary>
/// <param name="Kind">The kind of the second factor.</param>
/// <param name="LocalAccountId">The identifier of the local account that enrolls.</param>
/// <param name="BindingId">The identifier of the session that began the enrollment.</param>
// See ADR-1566.
internal readonly record struct PendingEnrollmentOwner(
    string Kind,
    string LocalAccountId,
    string BindingId
);
