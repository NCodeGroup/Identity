// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Client.Options;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests.Options;

public class OpenIdClientOptionsValidatorTests : BaseTests
{
    private OpenIdClientOptionsValidator Validator { get; } = new();

    #region Validate Tests

    [Fact]
    public void Validate_WithDefaults_Succeeds()
    {
        var result = Validator.Validate(null, new OpenIdClientOptions());

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WithZeroTotalTimeout_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { TotalTimeout = TimeSpan.Zero }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.TotalTimeout), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithTotalTimeoutOverTheMaximum_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { TotalTimeout = TimeSpan.FromMinutes(6) }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.TotalTimeout), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithAttemptTimeoutBelowTenMilliseconds_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { AttemptTimeout = TimeSpan.FromMilliseconds(9) }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.AttemptTimeout), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithAttemptTimeoutGreaterThanTotalTimeout_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions
            {
                AttemptTimeout = TimeSpan.FromSeconds(20),
                TotalTimeout = TimeSpan.FromSeconds(15),
            }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.AttemptTimeout), result.FailureMessage);
        Assert.Contains(nameof(OpenIdClientOptions.TotalTimeout), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithNegativeMaxRetryAttempts_Fails()
    {
        var result = Validator.Validate(null, new OpenIdClientOptions { MaxRetryAttempts = -1 });

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.MaxRetryAttempts), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithMaxRetryAttemptsOverTen_Fails()
    {
        var result = Validator.Validate(null, new OpenIdClientOptions { MaxRetryAttempts = 11 });

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.MaxRetryAttempts), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithNegativeRetryDelay_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { RetryDelay = TimeSpan.FromSeconds(-1) }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.RetryDelay), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithRetriesOff_Succeeds()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { MaxRetryAttempts = 0, RetryDelay = TimeSpan.Zero }
        );

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WithNonPositiveMetadataRefreshInterval_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { MetadataRefreshInterval = TimeSpan.Zero }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.MetadataRefreshInterval), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithNonPositiveMinimumRefreshInterval_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { MinimumRefreshInterval = TimeSpan.Zero }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.MinimumRefreshInterval), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithNonPositiveStaleLifetime_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { StaleLifetime = TimeSpan.Zero }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.StaleLifetime), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithStaleLifetimeBelowRefreshInterval_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions
            {
                MetadataRefreshInterval = TimeSpan.FromHours(2),
                StaleLifetime = TimeSpan.FromHours(1),
            }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.StaleLifetime), result.FailureMessage);
    }

    [Fact]
    public void Validate_WithTinyMaxResponseSize_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { MaxResponseSizeBytes = 100 }
        );

        Assert.True(result.Failed);
        Assert.Contains(nameof(OpenIdClientOptions.MaxResponseSizeBytes), result.FailureMessage);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    public void Validate_WithBlankSigningAlgorithm_Fails(string? algorithm)
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { ClientAssertionSigningAlgorithms = ["ES256", algorithm!] }
        );

        Assert.True(result.Failed);
        Assert.Contains(
            nameof(OpenIdClientOptions.ClientAssertionSigningAlgorithms),
            result.FailureMessage
        );
    }

    [Theory]
    [InlineData("none")]
    [InlineData("NONE")]
    public void Validate_WithNoneSigningAlgorithm_Fails(string algorithm)
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { ClientAssertionSigningAlgorithms = [algorithm] }
        );

        Assert.True(result.Failed);
        Assert.Contains(
            nameof(OpenIdClientOptions.ClientAssertionSigningAlgorithms),
            result.FailureMessage
        );
    }

    [Fact]
    public void Validate_WithDuplicateSigningAlgorithm_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { ClientAssertionSigningAlgorithms = ["ES256", "ES256"] }
        );

        Assert.True(result.Failed);
        Assert.Contains(
            nameof(OpenIdClientOptions.ClientAssertionSigningAlgorithms),
            result.FailureMessage
        );
    }

    [Fact]
    public void Validate_WithValidSigningAlgorithms_Succeeds()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions { ClientAssertionSigningAlgorithms = ["ES256", "RS256"] }
        );

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenTheUpstreamBoundsAreValid_Succeeds()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions
            {
                Upstream = new OpenIdClientTransportOptions
                {
                    RefreshInterval = TimeSpan.FromMinutes(10),
                    StaleLifetime = TimeSpan.FromMinutes(30),
                    AttemptTimeout = TimeSpan.FromSeconds(5),
                    TotalTimeout = TimeSpan.FromSeconds(5),
                },
            }
        );

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenTheUpstreamStaleLifetimeIsBelowItsRefreshInterval_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions
            {
                Upstream = new OpenIdClientTransportOptions
                {
                    RefreshInterval = TimeSpan.FromHours(2),
                    StaleLifetime = TimeSpan.FromHours(1),
                },
            }
        );

        Assert.True(result.Failed);
        Assert.Contains("Upstream:StaleLifetime", result.FailureMessage);
    }

    [Fact]
    public void Validate_WhenAnUpstreamTimeIsNotPositive_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions
            {
                Upstream = new OpenIdClientTransportOptions { FailureLifetime = TimeSpan.Zero },
            }
        );

        Assert.True(result.Failed);
        Assert.Contains("Upstream:FailureLifetime", result.FailureMessage);
    }

    [Theory]
    [InlineData("AttemptTimeout", 9)]
    [InlineData("AttemptTimeout", 300_001)]
    [InlineData("TotalTimeout", 9)]
    [InlineData("TotalTimeout", 300_001)]
    public void Validate_WhenAnUpstreamTimeoutIsOutsideTheTimerRange_Fails(
        string member,
        int milliseconds
    )
    {
        var value = TimeSpan.FromMilliseconds(milliseconds);
        var upstream =
            member == "AttemptTimeout"
                ? new OpenIdClientTransportOptions { AttemptTimeout = value }
                : new OpenIdClientTransportOptions { TotalTimeout = value };

        var result = Validator.Validate(null, new OpenIdClientOptions { Upstream = upstream });

        Assert.True(result.Failed);
        Assert.Contains($"Upstream:{member} must be between", result.FailureMessage);
    }

    [Fact]
    public void Validate_WhenTheUpstreamBoundsAreAtTheirLimits_Succeeds()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions
            {
                Upstream = new OpenIdClientTransportOptions
                {
                    AttemptTimeout = TimeSpan.FromMilliseconds(10),
                    TotalTimeout = TimeSpan.FromMinutes(5),
                    MaxResponseSizeBytes = 1024,
                },
            }
        );

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_WhenTheUpstreamMaxResponseSizeIsBelowTheFloor_Fails()
    {
        var result = Validator.Validate(
            null,
            new OpenIdClientOptions
            {
                Upstream = new OpenIdClientTransportOptions { MaxResponseSizeBytes = 1023 },
            }
        );

        Assert.True(result.Failed);
        Assert.Contains(
            "Upstream:MaxResponseSizeBytes must be at least 1024; it is 1023.",
            result.FailureMessage
        );
    }

    #endregion
}
