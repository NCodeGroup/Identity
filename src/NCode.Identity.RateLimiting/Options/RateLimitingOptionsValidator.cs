// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using Microsoft.Extensions.Options;

namespace NCode.Identity.RateLimiting.Options;

/// <summary>
/// Validates <see cref="RateLimitingOptions"/> when the host starts: each limit names a registered rate-limit
/// descriptor that counts a surface the host scope judges, and is at least one, so a misspelled, misplaced or mistyped
/// limit stops the host instead of leaving the default in force. A name no registered descriptor has fails with the
/// registered names, and a descriptor that counts only surfaces the host scope does not judge, such as the limits a
/// tenant's settings set, fails with the surfaces it counts and those the host scope judges, so the operator sees where
/// the limit belongs.
/// </summary>
/// <param name="descriptors">The catalog of the registered rate-limit descriptors.</param>
/// <param name="hostSurfaces">The registered surfaces the host scope judges.</param>
// See ADR-1246 and ADR-1137.
internal sealed class RateLimitingOptionsValidator(
    IRateLimitDescriptorCatalog descriptors,
    IEnumerable<HostRateLimitSurface> hostSurfaces
) : IValidateOptions<RateLimitingOptions>
{
    /// <summary>
    /// Gets the catalog of the registered rate-limit descriptors.
    /// </summary>
    private IRateLimitDescriptorCatalog Descriptors { get; } = descriptors;

    /// <summary>
    /// Gets the names of the registered surfaces the host scope judges.
    /// </summary>
    private FrozenSet<string> HostSurfaces { get; } =
        hostSurfaces.Select(static surface => surface.Name).ToFrozenSet(StringComparer.Ordinal);

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, RateLimitingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];
        string? registered = null;
        foreach (var (descriptorName, limit) in options.Limits)
        {
            var path =
                $"{RateLimitingOptions.SectionName}:{nameof(RateLimitingOptions.Limits)}:{descriptorName}";

            if (!Descriptors.TryGet(descriptorName, out var descriptor))
            {
                registered ??= DescribeRegisteredNames();
                failures.Add($"'{path}' names no registered rate limit; {registered}.");
            }
            else if (!CountsAHostSurface(descriptor))
            {
                var counted = DescribeNames(descriptor.Surfaces);
                var judged = DescribeHostSurfaces();
                failures.Add(
                    $"'{path}' names a rate limit of the surfaces {counted}, which the host scope does not judge; {judged}."
                );
            }

            if (limit < 1)
                failures.Add($"'{path}' must be at least 1; it is {limit}.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>
    /// Determines whether a descriptor counts a surface the host scope judges.
    /// </summary>
    /// <param name="descriptor">The registered descriptor a limit names.</param>
    /// <returns><see langword="true"/> when one of the descriptor's surfaces is a registered host surface; otherwise,
    /// <see langword="false"/>.</returns>
    private bool CountsAHostSurface(RateLimitDescriptor descriptor)
    {
        foreach (var surface in descriptor.Surfaces)
        {
            if (HostSurfaces.Contains(surface))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Describes the names of the registered descriptors, sorted ordinally, for a failure that names none of them.
    /// </summary>
    /// <returns>The registered names, or that none is registered.</returns>
    private string DescribeRegisteredNames()
    {
        var names = Descriptors.Names;
        if (names.Count == 0)
            return "no rate limit is registered";

        var described = DescribeNames(names);
        return $"the registered rate limits are {described}";
    }

    /// <summary>
    /// Describes the surfaces the host scope judges, sorted ordinally, for a failure that names a limit of none of
    /// them.
    /// </summary>
    /// <returns>The registered host surfaces, or that none is registered.</returns>
    private string DescribeHostSurfaces()
    {
        if (HostSurfaces.Count == 0)
            return "no surface is registered for the host scope";

        var described = DescribeNames(HostSurfaces);
        return $"the host scope judges the surfaces {described}";
    }

    /// <summary>
    /// Joins names, sorted ordinally, with a comma.
    /// </summary>
    /// <param name="names">The names to join.</param>
    /// <returns>The sorted names, separated by a comma and a space.</returns>
    private static string DescribeNames(IEnumerable<string> names)
    {
        var sorted = names.Order(StringComparer.Ordinal);
        return string.Join(", ", sorted);
    }
}
