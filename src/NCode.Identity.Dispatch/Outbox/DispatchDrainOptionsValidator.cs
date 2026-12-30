// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Time;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Validates the outbox drain's options when the host starts, so a claim that expires before a job's attempt can end, a
/// poll that never waits or a pass that runs no job stops the host instead of running a job twice or never.
/// </summary>
// See ADR-1558.
internal sealed class DispatchDrainOptionsValidator(IDispatchJobKindRegistry kindRegistry)
    : IValidateOptions<DispatchDrainOptions>
{
    /// <summary>
    /// Gets the registry whose kinds' timeouts a claim must outlast.
    /// </summary>
    private IDispatchJobKindRegistry KindRegistry { get; } = kindRegistry;

    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, DispatchDrainOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];

        if (!TimerPeriod.IsValid(options.PollInterval))
        {
            failures.Add(
                $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.PollInterval)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.PollInterval)}') must be between {TimerPeriod.MinValue} and {TimerPeriod.MaxValue}, the periods a timer accepts; it is {options.PollInterval}."
            );
        }

        if (options.MaxConcurrentJobs < 1)
        {
            failures.Add(
                $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.MaxConcurrentJobs)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.MaxConcurrentJobs)}') must be at least 1; it is {options.MaxConcurrentJobs}."
            );
        }

        if (options.MaxInFlightPerTenant < 0)
        {
            failures.Add(
                $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.MaxInFlightPerTenant)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.MaxInFlightPerTenant)}') must not be negative; it is {options.MaxInFlightPerTenant}."
            );
        }

        if (!TimerPeriod.IsValid(options.PermitDeferral))
        {
            failures.Add(
                $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.PermitDeferral)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.PermitDeferral)}') must be between {TimerPeriod.MinValue} and {TimerPeriod.MaxValue}, the periods a timer accepts; it is {options.PermitDeferral}."
            );
        }

        if (!TimerPeriod.IsValid(options.MetricsInterval))
        {
            failures.Add(
                $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.MetricsInterval)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.MetricsInterval)}') must be between {TimerPeriod.MinValue} and {TimerPeriod.MaxValue}, the periods a timer accepts; it is {options.MetricsInterval}."
            );
        }

        if (!TimerPeriod.IsValid(options.PruneInterval))
        {
            failures.Add(
                $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.PruneInterval)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.PruneInterval)}') must be between {TimerPeriod.MinValue} and {TimerPeriod.MaxValue}, the periods a timer accepts; it is {options.PruneInterval}."
            );
        }

        if (
            options.DeliveredRetention <= TimeSpan.Zero
            || options.DeliveredRetention > DispatchDrainOptions.MaxDeliveredRetention
        )
        {
            failures.Add(
                $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.DeliveredRetention)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.DeliveredRetention)}') must be greater than zero and at most {DispatchDrainOptions.MaxDeliveredRetention}; it is {options.DeliveredRetention}."
            );
        }

        if (options.ClaimDuration <= TimeSpan.Zero)
        {
            failures.Add(
                $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.ClaimDuration)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.ClaimDuration)}') must be greater than zero; it is {options.ClaimDuration}."
            );
        }
        else
        {
            var longest = KindRegistry
                .Kinds.OrderByDescending(kind => kind.Options.Timeout)
                .FirstOrDefault();
            if (longest is not null && options.ClaimDuration <= longest.Options.Timeout)
            {
                failures.Add(
                    $"{nameof(DispatchDrainOptions)}.{nameof(DispatchDrainOptions.ClaimDuration)} ('{DispatchDrainOptions.SectionName}:{nameof(DispatchDrainOptions.ClaimDuration)}') must be greater than the longest job timeout, which is {longest.Options.Timeout} of the dispatch job kind '{longest.Name}'; it is {options.ClaimDuration}."
                );
            }
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
