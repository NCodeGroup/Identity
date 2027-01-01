// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// A second-factor kind the chooser page offers: the name the button posts and the label it shows.
/// </summary>
internal sealed record InteractiveSecondFactorOption
{
    /// <summary>
    /// Gets the name of the kind, which the button posts.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the label of the kind in the language of the page.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets a value indicating whether only the bundle's page can offer the kind, so the page shows its button once the
    /// bundle draws it.
    /// </summary>
    public bool RequiresScript { get; init; }
}
