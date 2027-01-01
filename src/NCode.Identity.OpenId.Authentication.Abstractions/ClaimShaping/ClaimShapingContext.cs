// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// The context in which an <see cref="IClaimShaper"/> shapes the claims of one token or response.
/// </summary>
// See ADR-1570.
[PublicAPI]
public sealed class ClaimShapingContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ClaimShapingContext"/> class.
    /// </summary>
    /// <param name="shapingEvent">The event that describes the token or response.</param>
    /// <param name="api">The API that reads and changes the claims.</param>
    public ClaimShapingContext(ClaimShapingEvent shapingEvent, IClaimShapingApi api)
    {
        ArgumentNullException.ThrowIfNull(shapingEvent);
        ArgumentNullException.ThrowIfNull(api);

        Event = shapingEvent;
        Api = api;
    }

    /// <summary>
    /// Gets the event that describes the token or response.
    /// </summary>
    public ClaimShapingEvent Event { get; }

    /// <summary>
    /// Gets the API that reads and changes the claims.
    /// </summary>
    public IClaimShapingApi Api { get; }
}
