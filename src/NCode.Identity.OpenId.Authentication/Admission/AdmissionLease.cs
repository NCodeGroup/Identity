// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Admission;

/// <summary>
/// The place an admitted request holds in the replica's <see cref="IRequestAdmissionGate"/>, released once when the
/// lease is disposed, which the response does once it completes.
/// </summary>
/// <param name="admissionGate">The gate that admitted the request.</param>
// See ADR-1523.
internal sealed class AdmissionLease(IRequestAdmissionGate admissionGate) : IDisposable
{
    /// <summary>
    /// Gets the gate that admitted the request.
    /// </summary>
    private IRequestAdmissionGate AdmissionGate { get; } = admissionGate;

    /// <summary>
    /// Gets or sets a value indicating whether the lease released its place.
    /// </summary>
    private bool IsReleased { get; set; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (IsReleased)
            return;

        IsReleased = true;
        AdmissionGate.Exit();
    }
}
