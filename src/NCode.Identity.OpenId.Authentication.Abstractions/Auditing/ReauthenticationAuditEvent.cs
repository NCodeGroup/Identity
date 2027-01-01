// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.Events.Audit;

namespace NCode.Identity.OpenId.Authentication.Auditing;

/// <summary>
/// An audit event raised when a signed-in end user presents their password again, before a change of their second
/// factors. The <see cref="IAuditEvent.Outcome"/> distinguishes a right password from a refused one; the password is
/// never recorded. A second factor that the confirmation asks for as well is a <see cref="SecondFactorAuditEvent"/>.
/// </summary>
// See ADR-1566.
[PublicAPI]
public sealed record ReauthenticationAuditEvent : AuditEvent
{
    /// <inheritdoc />
    public override string EventName => OpenIdAuditEventNames.Reauthentication;

    /// <inheritdoc />
    public override string EventCategory => AuditEventCategories.Authentication;

    /// <summary>
    /// Gets the identifier of the local account whose password was presented.
    /// </summary>
    public required string LocalAccountId { get; init; }

    /// <inheritdoc />
    /// <remarks>
    /// Lists the local account as the event's only resource.
    /// </remarks>
    public override IReadOnlyList<AuditResource> Resources =>
        [new AuditResource(AuditResourceTypes.LocalAccount, LocalAccountId)];
}
