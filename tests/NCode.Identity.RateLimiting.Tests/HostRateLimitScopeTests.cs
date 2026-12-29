// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NCode.Coordination;
using NCode.Identity.RateLimiting.Logging;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class HostRateLimitScopeTests : BaseTests
{
    private const string SurfaceName = "surface";

    private static Keyspace Keyspace { get; } = new("cluster", ["host", "rate-limits"]);

    private FakeLogger<HostRateLimitScope> Logger { get; } = new();

    #region Scaffolding

    private HostRateLimitScope CreateScope(params (string Name, int Limit)[] limits)
    {
        var limitsByName = limits.ToDictionary(
            static pair => pair.Name,
            static pair => pair.Limit,
            StringComparer.Ordinal
        );
        return new HostRateLimitScope(SurfaceName, Keyspace, limitsByName, Logger);
    }

    private static RateLimitDescriptor CreateDescriptor(string name, int? defaultLimit = null) =>
        new()
        {
            Name = name,
            Surfaces = [SurfaceName],
            Stage = RateLimitStages.Request,
            Window = TimeSpan.FromMinutes(1),
            IsSliding = true,
            DefaultLimit = defaultLimit,
            PartitionValueSelector = static _ => string.Empty,
        };

    #endregion

    #region Keyspace Tests

    [Fact]
    public void Keyspace_Always_IsTheKeyspaceItWasGiven()
    {
        var scope = CreateScope();

        Assert.Same(Keyspace, scope.Keyspace);
    }

    #endregion

    #region GetAllowance Tests

    [Fact]
    public void GetAllowance_WhenTheHostSetsALimit_ReturnsItWithoutOverage()
    {
        var scope = CreateScope(("limit", 7));
        var descriptor = CreateDescriptor("limit", defaultLimit: 100);

        var allowance = scope.GetAllowance(descriptor);

        Assert.Equal(new RateLimitAllowance(7, 0), allowance);
    }

    [Fact]
    public void GetAllowance_WhenTheGivenLimitsChangeAfterwards_ReturnsTheLimitTheScopeWasCreatedWith()
    {
        var limits = new Dictionary<string, int>(StringComparer.Ordinal) { ["limit"] = 7 };
        var scope = new HostRateLimitScope(SurfaceName, Keyspace, limits, Logger);
        limits["limit"] = 9;
        var descriptor = CreateDescriptor("limit", defaultLimit: 100);

        var allowance = scope.GetAllowance(descriptor);

        Assert.Equal(new RateLimitAllowance(7, 0), allowance);
    }

    [Fact]
    public void GetAllowance_WhenTheHostSetsNoLimit_ReturnsTheDefaultLimit()
    {
        var scope = CreateScope(("other", 7));
        var descriptor = CreateDescriptor("limit", defaultLimit: 100);

        var allowance = scope.GetAllowance(descriptor);

        Assert.Equal(new RateLimitAllowance(100, 0), allowance);
    }

    [Fact]
    public void GetAllowance_WhenNeitherTheHostNorTheDescriptorSetsALimit_ReturnsNull()
    {
        var scope = CreateScope();
        var descriptor = CreateDescriptor("limit");

        var allowance = scope.GetAllowance(descriptor);

        Assert.Null(allowance);
    }

    [Fact]
    public void GetAllowance_WhenTheDescriptorIsNull_Throws()
    {
        var scope = CreateScope();

        Assert.Throws<ArgumentNullException>(() => scope.GetAllowance(null!));
    }

    #endregion

    #region OnJudged Tests

    [Fact]
    public void OnJudged_WhenALimitRefuses_LogsTheSurfaceTheLimitNameAndTheLimit()
    {
        var scope = CreateScope();
        var admitted = CreateDescriptor("first", defaultLimit: 10);
        var refused = CreateDescriptor("second", defaultLimit: 5);
        RateLimitJudgement[] judgements =
        [
            new(admitted, "203.0.113.7", new RateLimitAllowance(10, 0), RateLimitResults.Admitted),
            new(refused, "203.0.113.7", new RateLimitAllowance(5, 0), RateLimitResults.Rejected),
        ];
        var decision = new RateLimitDecision(TimeSpan.FromSeconds(3));

        scope.OnJudged(RateLimitStages.Request, judgements, decision);

        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.RateLimitExceeded, record.Id.Id);
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Contains("'surface'", record.Message, StringComparison.Ordinal);
        Assert.Contains("'second'", record.Message, StringComparison.Ordinal);
        Assert.Contains(" 5 ", record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("203.0.113.7", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnJudged_WhenEveryLimitAdmits_LogsNothing()
    {
        var scope = CreateScope();
        var descriptor = CreateDescriptor("first", defaultLimit: 10);
        RateLimitJudgement[] judgements =
        [
            new(descriptor, string.Empty, new RateLimitAllowance(10, 0), RateLimitResults.Admitted),
        ];

        scope.OnJudged(RateLimitStages.Request, judgements, RateLimitDecision.Admitted);

        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    [Fact]
    public void OnJudged_WhenARejectedLimitHasNoAllowance_LogsNothing()
    {
        var scope = CreateScope();
        var descriptor = CreateDescriptor("first");
        RateLimitJudgement[] judgements =
        [
            new(descriptor, string.Empty, null, RateLimitResults.Rejected),
        ];

        scope.OnJudged(RateLimitStages.Request, judgements, RateLimitDecision.Admitted);

        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    [Fact]
    public void OnJudged_WhenTheJudgementsAreNull_Throws()
    {
        var scope = CreateScope();

        Assert.Throws<ArgumentNullException>(() =>
            scope.OnJudged(RateLimitStages.Request, null!, RateLimitDecision.Admitted)
        );
    }

    #endregion
}
