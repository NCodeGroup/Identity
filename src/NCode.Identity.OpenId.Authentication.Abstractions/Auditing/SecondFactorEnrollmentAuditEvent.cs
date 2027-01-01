// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Events.Audit;

namespace NCode.Identity.OpenId.Authentication.Auditing;

/// <summary>
/// An audit event raised when an end user enrolls a second-factor credential, such as an authenticator app. An
/// enrollment that is never confirmed stores no credential and raises none.
/// </summary>
// See ADR-1566.
[PublicAPI]
public sealed record SecondFactorEnrollmentAuditEvent : AuditEvent, ISupportAuditDetails
{
    /// <inheritdoc />
    public override string EventName => OpenIdAuditEventNames.SecondFactorEnrollment;

    /// <inheritdoc />
    public override string EventCategory => AuditEventCategories.Authentication;

    /// <summary>
    /// Gets the identifier of the local account that holds the enrolled credential.
    /// </summary>
    public required string LocalAccountId { get; init; }

    /// <summary>
    /// Gets the kind of the second factor, such as <c>totp</c>, or an extension's own name.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the identifier of the credential.
    /// </summary>
    public required string CredentialId { get; init; }

    /// <inheritdoc />
    /// <remarks>
    /// Lists the local account as the event's only resource.
    /// </remarks>
    public override IReadOnlyList<AuditResource> Resources =>
        [new AuditResource(AuditResourceTypes.LocalAccount, LocalAccountId)];

    /// <inheritdoc />
    public bool HasAuditDetails => true;

    /// <inheritdoc />
    /// <remarks>
    /// Writes the <c>kind</c> and the <c>credential_id</c>; never the credential's name, secret or code.
    /// </remarks>
    public void WriteAuditDetails(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteString("kind", Kind);
        writer.WriteString("credential_id", CredentialId);
    }
}
