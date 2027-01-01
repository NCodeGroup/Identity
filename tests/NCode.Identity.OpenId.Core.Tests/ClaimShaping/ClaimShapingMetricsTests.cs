// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Principals;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingMetricsTests : BaseTests, IAsyncLifetime
{
    // The names, unit and attributes are the metrics reference's contract, so the tests spell them out.
    private const string MeterName = "NCode.Identity.OpenId.Authentication";
    private const string InstrumentName = "ncode.identity.claim_shaping.duration";
    private const string ShaperNameTag = "ncode.identity.claim_shaper.name";
    private const string StageTag = "ncode.identity.claim_shaping.stage";
    private const string OutcomeTag = "ncode.identity.claim_shaping.outcome";
    private const string AppliedOutcome = "applied";
    private const string FailedOutcome = "failed";

    private const string Secret = "super-secret-claim-value";

    private FakeTimeProvider TimeProvider { get; } = new();
    private ServiceProvider MetricsProvider { get; } =
        new ServiceCollection().AddMetrics().BuildServiceProvider();
    private MetricCollector<double> Collector { get; }
    private FakeLogger<ClaimShapingRunner> Logger { get; } = new();
    private ClaimShapingRunner Runner { get; }

    public ClaimShapingMetricsTests()
    {
        var meterFactory = MetricsProvider.GetRequiredService<IMeterFactory>();
        Collector = new MetricCollector<double>(meterFactory, MeterName, InstrumentName);
        Runner = new ClaimShapingRunner(
            new DefaultClaimShaperCatalog([
                new ClaimShaperRegistration
                {
                    Name = "writing",
                    Stages = [ClaimShapingStages.AccessToken],
                    ShaperType = typeof(WritingShaper),
                },
                new ClaimShaperRegistration
                {
                    Name = "throwing",
                    Stages = [ClaimShapingStages.IdToken],
                    ShaperType = typeof(ThrowingShaper),
                },
            ]),
            TimeProvider,
            new AuthenticationMetrics(meterFactory),
            Logger
        );
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Collector.Dispose();
        }

        base.Dispose(disposing);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await MetricsProvider.DisposeAsync();
    }

    #region Scaffolding

    private sealed class WritingShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        )
        {
            context.Api.Add("written", Secret);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => throw new InvalidOperationException("boom");
    }

    private async ValueTask RunShaperAsync(string stage, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services.AddSingleton<WritingShaper>();
        services.AddSingleton<ThrowingShaper>();
        DefaultHttpContext http = new() { RequestServices = services.BuildServiceProvider() };

        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockClient = CreateStrictMock<OpenIdClient>();
        mockContext.SetupGet(x => x.Http).Returns(http).Verifiable();

        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        IReadOnlyCollection<string>? selection = null;
        mockSettings
            .Setup(x =>
                x.TryGetValue(It.IsAny<SettingKey<IReadOnlyCollection<string>>>(), out selection)
            )
            .Returns(false)
            .Verifiable();
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();

        var @event = new ClaimShapingEvent(
            stage,
            "tenant-1",
            "client-1",
            grantType: null,
            effectiveScopes: [],
            resources: [],
            requestClaims: null,
            subjectId: null,
            acr: null,
            authenticationMethods: [],
            authTime: null,
            identityProvider: null,
            metadataFactory: _ => ValueTask.FromResult<PrincipalMetadata?>(null)
        );
        var api = new DefaultClaimShapingApi(
            new Dictionary<string, object>(StringComparer.Ordinal)
        );

        await Runner.RunAsync(
            stage,
            Runner.GetApplying(stage, mockClient.Object),
            mockContext.Object,
            @event,
            api,
            cancellationToken
        );
    }

    private void AssertTags(string name, string stage, string outcome)
    {
        Assert.Equal("s", Collector.Instrument?.Unit);
        var measurement = Assert.Single(Collector.GetMeasurementSnapshot());
        Assert.Equal(name, measurement.Tags[ShaperNameTag]);
        Assert.Equal(stage, measurement.Tags[StageTag]);
        Assert.Equal(outcome, measurement.Tags[OutcomeTag]);
        Assert.DoesNotContain(measurement.Tags, tag => Equals(tag.Value, Secret));
        Assert.DoesNotContain(
            Logger.Collector.GetSnapshot(),
            record => record.Message.Contains(Secret, StringComparison.Ordinal)
        );
    }

    #endregion

    #region RunAsync Tests

    [Fact]
    public async Task RunAsync_AppliedShaper_RecordsOneMeasurement()
    {
        await RunShaperAsync(ClaimShapingStages.AccessToken, CancellationToken.None);

        AssertTags("writing", ClaimShapingStages.AccessToken, AppliedOutcome);
    }

    [Fact]
    public async Task RunAsync_FailedShaper_RecordsOneMeasurement()
    {
        await Assert.ThrowsAsync<ClaimShapingException>(async () =>
            await RunShaperAsync(ClaimShapingStages.IdToken, CancellationToken.None)
        );

        AssertTags("throwing", ClaimShapingStages.IdToken, FailedOutcome);
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Equal(EventIds.ClaimShaperFailed, record.Id.Id);
        Assert.Contains("throwing", record.Message, StringComparison.Ordinal);
    }

    #endregion
}
