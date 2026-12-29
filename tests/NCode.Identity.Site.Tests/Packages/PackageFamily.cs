// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Site.Packages;

/// <summary>
/// A capability family of packages: its page in the Packages section, <c>docs/site/packages/{Slug}.mdx</c>, and its
/// page of the API map, <c>docs/site/reference/api-map/{Slug}.mdx</c>.
/// </summary>
/// <param name="Slug">The name of the family's pages, lower-case words joined by hyphens.</param>
/// <param name="Title">The family's name, the title of its pages.</param>
/// <param name="Packages">The IDs of the family's packages, each the name of a project folder under
/// <c>src/</c>.</param>
public sealed record PackageFamily(
    string Slug,
    string Title,
    IReadOnlyList<string> Packages
)
{
    /// <summary>
    /// Gets the path of the family's page in the Packages section, from the site's root with its trailing slash.
    /// </summary>
    public string PagePath => $"/packages/{Slug}/";
}
