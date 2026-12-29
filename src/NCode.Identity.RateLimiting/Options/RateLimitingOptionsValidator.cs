// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;

namespace NCode.Identity.RateLimiting.Options;

/// <summary>
/// Validates <see cref="RateLimitingOptions"/> when the host starts: each limit names a registered rate-limit
/// descriptor and is at least one, so a misspelled or mistyped limit stops the host instead of leaving the default in
/// force.
/// </summary>
/// <param name="descriptors">The catalog of the registered rate-limit descriptors.</param>
// See ADR-1246 and ADR-1137.
internal sealed class RateLimitingOptionsValidator(IRateLimitDescriptorCatalog descriptors)
    : IValidateOptions<RateLimitingOptions>
{
    /// <summary>
    /// Gets the catalog of the registered rate-limit descriptors.
    /// </summary>
    private IRateLimitDescriptorCatalog Descriptors { get; } = descriptors;

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, RateLimitingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];
        foreach (var (descriptorName, limit) in options.Limits)
        {
            var path =
                $"{RateLimitingOptions.SectionName}:{nameof(RateLimitingOptions.Limits)}:{descriptorName}";

            if (!Descriptors.Contains(descriptorName))
                failures.Add($"'{path}' names no registered rate limit.");

            if (limit < 1)
                failures.Add($"'{path}' must be at least 1; it is {limit}.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
