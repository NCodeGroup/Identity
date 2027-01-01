// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.OpenId.Accounts.Authentication.Enrollments;

/// <summary>
/// Represents the state of one pending second-factor enrollment that is stored as a coordination record: the secret, as
/// an envelope under the tenant's master key, and the guesses counted so far.
/// </summary>
/// <param name="ProtectedSecret">The envelope that protects the secret of the enrollment.</param>
/// <param name="Attempts">The number of responses counted against the enrollment, the right one included.</param>
/// <param name="ExpiresWhen">The instant after which the enrollment no longer exists.</param>
// See ADR-1566.
// A data record with no behavior to test.
[ExcludeFromCodeCoverage]
internal sealed record PendingEnrollmentState(
    string ProtectedSecret,
    int Attempts,
    DateTimeOffset ExpiresWhen
);
