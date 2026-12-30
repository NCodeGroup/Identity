// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Dispatch.Outbox;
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

    #endregion
}
