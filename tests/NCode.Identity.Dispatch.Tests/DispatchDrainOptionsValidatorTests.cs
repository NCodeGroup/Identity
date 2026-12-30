// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Dispatch.Outbox;
using NCode.Identity.Time;
using Xunit;

namespace NCode.Identity.Dispatch;

public class DispatchDrainOptionsValidatorTests
{
    private sealed record SampleJob : IDispatchJob;

    private sealed class SampleHandler : IDispatchJobHandler<SampleJob>
    {
        public ValueTask HandleAsync(
            SampleJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private static DispatchDrainOptionsValidator CreateValidator(TimeSpan kindTimeout)
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobHandler<SampleJob, SampleHandler>(
            "sample-delivery",
            kindOptions => kindOptions.Timeout = kindTimeout
        );

        var provider = serviceCollection.BuildServiceProvider();
        return new DispatchDrainOptionsValidator(
            provider.GetRequiredService<IDispatchJobKindRegistry>()
        );
    }

    #region Validate Tests

    [Fact]
    public void Validate_WithTheDefaultsAndAFiveMinuteKind_Succeeds()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));

        var result = validator.Validate(null, new DispatchDrainOptions());

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenPollIntervalIsZero_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { PollInterval = TimeSpan.Zero };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.PollInterval ('Dispatch:Drain:PollInterval')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(nameof(DispatchDrainOptions.MetricsInterval), 0)]
    [InlineData(nameof(DispatchDrainOptions.PruneInterval), 0)]
    [InlineData(nameof(DispatchDrainOptions.MetricsInterval), 4_294_967_295)]
    [InlineData(nameof(DispatchDrainOptions.PruneInterval), 4_294_967_295)]
    public void Validate_WhenAReportingOrPruneIntervalIsOutsideTheTimerPeriods_Fails(
        string property,
        long milliseconds
    )
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions();
        var interval = TimeSpan.FromMilliseconds(milliseconds);
        typeof(DispatchDrainOptions).GetProperty(property)!.SetValue(options, interval);

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            $"DispatchDrainOptions.{property} ('Dispatch:Drain:{property}')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(nameof(DispatchDrainOptions.MetricsInterval), 1)]
    [InlineData(nameof(DispatchDrainOptions.PruneInterval), 1)]
    [InlineData(nameof(DispatchDrainOptions.MetricsInterval), 4_294_967_294)]
    [InlineData(nameof(DispatchDrainOptions.PruneInterval), 4_294_967_294)]
    public void Validate_WhenAReportingOrPruneIntervalIsAtAnEdgeOfTheTimerPeriods_Succeeds(
        string property,
        long milliseconds
    )
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions();
        var interval = TimeSpan.FromMilliseconds(milliseconds);
        typeof(DispatchDrainOptions).GetProperty(property)!.SetValue(options, interval);

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenDeliveredRetentionIsNotPositive_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { DeliveredRetention = TimeSpan.Zero };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.DeliveredRetention ('Dispatch:Drain:DeliveredRetention')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Validate_WhenDeliveredRetentionExceedsTheMaximum_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var retention = DispatchDrainOptions.MaxDeliveredRetention + TimeSpan.FromTicks(1);
        var options = new DispatchDrainOptions { DeliveredRetention = retention };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.DeliveredRetention ('Dispatch:Drain:DeliveredRetention')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(1)]
    [InlineData(36500L * TimeSpan.TicksPerDay)]
    public void Validate_WhenDeliveredRetentionIsAtAnEdge_Succeeds(long ticks)
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { DeliveredRetention = TimeSpan.FromTicks(ticks) };

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenMaxInFlightPerTenantIsNegative_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { MaxInFlightPerTenant = -1 };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.MaxInFlightPerTenant ('Dispatch:Drain:MaxInFlightPerTenant')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Validate_WhenMaxInFlightPerTenantIsZero_Succeeds()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { MaxInFlightPerTenant = 0 };

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenPermitDeferralIsZero_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { PermitDeferral = TimeSpan.Zero };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.PermitDeferral ('Dispatch:Drain:PermitDeferral')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Validate_WhenMaxConcurrentJobsIsZero_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { MaxConcurrentJobs = 0 };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.MaxConcurrentJobs ('Dispatch:Drain:MaxConcurrentJobs')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Validate_WhenClaimDurationEqualsAKindsTimeout_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { ClaimDuration = TimeSpan.FromMinutes(5) };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.ClaimDuration ('Dispatch:Drain:ClaimDuration')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
        Assert.Contains("'sample-delivery'", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_WhenClaimDurationIsZero_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var options = new DispatchDrainOptions { ClaimDuration = TimeSpan.Zero };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.ClaimDuration ('Dispatch:Drain:ClaimDuration')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Validate_WhenPollIntervalIsTheShortestTimerPeriod_Succeeds()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var pollInterval = TimerPeriod.MinValue;
        var options = new DispatchDrainOptions { PollInterval = pollInterval };

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenPollIntervalIsTheLongestTimerPeriod_Succeeds()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var pollInterval = TimerPeriod.MaxValue;
        var options = new DispatchDrainOptions { PollInterval = pollInterval };

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenPollIntervalIsShorterThanATimerAccepts_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var pollInterval = TimerPeriod.MinValue - TimeSpan.FromTicks(1);
        var options = new DispatchDrainOptions { PollInterval = pollInterval };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.PollInterval ('Dispatch:Drain:PollInterval')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Validate_WhenPollIntervalIsLongerThanATimerAccepts_Fails()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var pollInterval = TimerPeriod.MaxValue + TimeSpan.FromTicks(1);
        var options = new DispatchDrainOptions { PollInterval = pollInterval };

        var result = validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            "DispatchDrainOptions.PollInterval ('Dispatch:Drain:PollInterval')",
            result.FailureMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Validate_WhenMaxConcurrentJobsIsOne_Succeeds()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var maxConcurrentJobs = 1;
        var options = new DispatchDrainOptions { MaxConcurrentJobs = maxConcurrentJobs };

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenClaimDurationIsJustLongerThanAKindsTimeout_Succeeds()
    {
        var validator = CreateValidator(TimeSpan.FromMinutes(5));
        var claimDuration = TimeSpan.FromMinutes(5) + TimeSpan.FromTicks(1);
        var options = new DispatchDrainOptions { ClaimDuration = claimDuration };

        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
    }

    #endregion
}
