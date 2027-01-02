// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Jose.Algorithms;

namespace NCode.Identity.OpenId.Client.Options;

/// <summary>
/// Validates <see cref="OpenIdClientOptions"/> when the host starts, so an interval or limit that cannot work stops the
/// host instead of failing on the first request.
/// </summary>
internal sealed class OpenIdClientOptionsValidator : IValidateOptions<OpenIdClientOptions>
{
    private static TimeSpan MinTimeout { get; } = TimeSpan.FromMilliseconds(10);
    private static TimeSpan MaxTimeout { get; } = TimeSpan.FromMinutes(5);

    private const int MaxRetryAttemptsLimit = 10;
    private const int MinMaxResponseSizeBytes = 1024;

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, OpenIdClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];

        if (options.MetadataRefreshInterval <= TimeSpan.Zero)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.MetadataRefreshInterval)} must be greater than zero; it is {options.MetadataRefreshInterval}."
            );
        }

        if (options.MinimumRefreshInterval <= TimeSpan.Zero)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.MinimumRefreshInterval)} must be greater than zero; it is {options.MinimumRefreshInterval}."
            );
        }

        if (options.StaleLifetime <= TimeSpan.Zero)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.StaleLifetime)} must be greater than zero; it is {options.StaleLifetime}."
            );
        }

        AddHttpFailures(options, failures);

        if (options.StaleLifetime < options.MetadataRefreshInterval)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.StaleLifetime)} must be at least {nameof(OpenIdClientOptions.MetadataRefreshInterval)} ({options.MetadataRefreshInterval}); it is {options.StaleLifetime}."
            );
        }

        if (options.MaxResponseSizeBytes < MinMaxResponseSizeBytes)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.MaxResponseSizeBytes)} must be at least {MinMaxResponseSizeBytes}; it is {options.MaxResponseSizeBytes}."
            );
        }

        var seenAlgorithms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var algorithm in options.ClientAssertionSigningAlgorithms ?? [])
        {
            if (string.IsNullOrWhiteSpace(algorithm))
            {
                failures.Add(
                    $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.ClientAssertionSigningAlgorithms)} must not contain a null, empty or whitespace entry."
                );
            }
            else if (
                string.Equals(
                    algorithm,
                    AlgorithmNames.DigitalSignature.None,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                failures.Add(
                    $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.ClientAssertionSigningAlgorithms)} must not contain 'none'; an unsecured client assertion is never acceptable."
                );
            }
            else if (!seenAlgorithms.Add(algorithm))
            {
                failures.Add(
                    $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.ClientAssertionSigningAlgorithms)} must not contain duplicates; '{algorithm}' appears more than once."
                );
            }
        }

        AddUpstreamFailures(options.Upstream, failures);

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>
    /// Adds the failures of the options of the upstream transport.
    /// </summary>
    /// <param name="upstream">The <see cref="OpenIdClientTransportOptions"/> to check, or
    /// <see langword="null"/>.</param>
    /// <param name="failures">The failures to add to.</param>
    private static void AddUpstreamFailures(
        OpenIdClientTransportOptions? upstream,
        List<string> failures
    )
    {
        if (upstream is null)
        {
            failures.Add($"{nameof(OpenIdClientOptions)}.Upstream must not be null.");
            return;
        }

        AddNonPositiveTimeFailure(
            failures,
            nameof(upstream.RefreshInterval),
            upstream.RefreshInterval
        );
        AddNonPositiveTimeFailure(failures, nameof(upstream.StaleLifetime), upstream.StaleLifetime);
        AddNonPositiveTimeFailure(
            failures,
            nameof(upstream.MinimumRefreshInterval),
            upstream.MinimumRefreshInterval
        );
        AddNonPositiveTimeFailure(
            failures,
            nameof(upstream.FailureLifetime),
            upstream.FailureLifetime
        );
        AddTimeoutRangeFailure(
            failures,
            $"Upstream:{nameof(upstream.AttemptTimeout)}",
            upstream.AttemptTimeout
        );
        AddTimeoutRangeFailure(
            failures,
            $"Upstream:{nameof(upstream.TotalTimeout)}",
            upstream.TotalTimeout
        );

        if (upstream.MaxResponseSizeBytes < MinMaxResponseSizeBytes)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.Upstream:{nameof(upstream.MaxResponseSizeBytes)} must be at least {MinMaxResponseSizeBytes}; it is {upstream.MaxResponseSizeBytes}."
            );
        }

        if (upstream.StaleLifetime < upstream.RefreshInterval)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.Upstream:{nameof(upstream.StaleLifetime)} must be at least {nameof(upstream.RefreshInterval)} ({upstream.RefreshInterval}); it is {upstream.StaleLifetime}."
            );
        }

        if (upstream.TotalTimeout < upstream.AttemptTimeout)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.Upstream:{nameof(upstream.TotalTimeout)} must be at least {nameof(upstream.AttemptTimeout)} ({upstream.AttemptTimeout}); it is {upstream.TotalTimeout}."
            );
        }
    }

    /// <summary>
    /// Adds a failure when a value that feeds a timer is outside the range the timers accept.
    /// </summary>
    /// <param name="failures">The failures to add to.</param>
    /// <param name="label">The option's name, as it appears after the options type in the message.</param>
    /// <param name="value">The value to check.</param>
    private static void AddTimeoutRangeFailure(List<string> failures, string label, TimeSpan value)
    {
        if (value >= MinTimeout && value <= MaxTimeout)
            return;

        failures.Add(
            $"{nameof(OpenIdClientOptions)}.{label} must be between {MinTimeout} and {MaxTimeout}; it is {value}."
        );
    }

    /// <summary>
    /// Adds a failure when an upstream option's time is not greater than zero.
    /// </summary>
    /// <param name="failures">The failures to add to.</param>
    /// <param name="member">The option's name, as it appears after <c>Upstream:</c> in the message.</param>
    /// <param name="value">The value to check.</param>
    private static void AddNonPositiveTimeFailure(
        List<string> failures,
        string member,
        TimeSpan value
    )
    {
        if (value > TimeSpan.Zero)
            return;

        failures.Add(
            $"{nameof(OpenIdClientOptions)}.Upstream:{member} must be greater than zero; it is {value}."
        );
    }

    /// <summary>
    /// Adds the failures of the host transport's timeouts and retry options.
    /// </summary>
    /// <param name="options">The <see cref="OpenIdClientOptions"/> to check.</param>
    /// <param name="failures">The failures to add to.</param>
    private static void AddHttpFailures(OpenIdClientOptions options, List<string> failures)
    {
        AddTimeoutRangeFailure(
            failures,
            nameof(OpenIdClientOptions.AttemptTimeout),
            options.AttemptTimeout
        );
        AddTimeoutRangeFailure(
            failures,
            nameof(OpenIdClientOptions.TotalTimeout),
            options.TotalTimeout
        );

        if (options.AttemptTimeout > options.TotalTimeout)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.AttemptTimeout)} must not be greater than {nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.TotalTimeout)}; it is {options.AttemptTimeout} and the total is {options.TotalTimeout}."
            );
        }

        if (options.MaxRetryAttempts < 0 || options.MaxRetryAttempts > MaxRetryAttemptsLimit)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.MaxRetryAttempts)} must be between 0 and {MaxRetryAttemptsLimit}; it is {options.MaxRetryAttempts}."
            );
        }

        if (options.RetryDelay < TimeSpan.Zero || options.RetryDelay > MaxTimeout)
        {
            failures.Add(
                $"{nameof(OpenIdClientOptions)}.{nameof(OpenIdClientOptions.RetryDelay)} must be between {TimeSpan.Zero} and {MaxTimeout}; it is {options.RetryDelay}."
            );
        }
    }
}
