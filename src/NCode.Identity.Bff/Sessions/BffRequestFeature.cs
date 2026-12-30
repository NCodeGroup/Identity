// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace NCode.Identity.Bff.Sessions;

/// <summary>
/// Holds the per-request state that <c>UseBff()</c> sets up and that the session resolver reads. A request that an
/// error handler runs through the pipeline again keeps it.
/// </summary>
internal sealed class BffRequestFeature
{
    /// <summary>
    /// Gets the user the request arrived with, before authentication ran.
    /// </summary>
    public ClaimsPrincipal InitialUser { get; init; } = new(new ClaimsIdentity());

    /// <summary>
    /// Gets or sets a value indicating whether <c>UseBff()</c> completed its latest run for the request, so that its
    /// next run re-executes the request.
    /// </summary>
    public bool IsRunCompleted { get; set; }

    /// <summary>
    /// Gets or sets the endpoint that the BFF request checks were run for.
    /// </summary>
    public Endpoint? CheckedEndpoint { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the session of the request was resolved.
    /// </summary>
    public bool IsResolved { get; set; }

    /// <summary>
    /// Gets or sets the resolved session, or <see langword="null"/> when the request has none.
    /// </summary>
    public BffSessionState? Session { get; set; }

    /// <summary>
    /// Gets or sets the principal built from the resolved session.
    /// </summary>
    public ClaimsPrincipal? Principal { get; set; }
}
