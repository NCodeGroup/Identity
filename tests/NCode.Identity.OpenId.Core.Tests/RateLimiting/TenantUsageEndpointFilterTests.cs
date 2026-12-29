// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Moq;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Authentication.Usage;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Teams;
using NCode.Identity.OpenId.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.RateLimiting;

public sealed class TenantUsageEndpointFilterTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string TeamPath = "/team-1/";

    private Mock<ITenantUsageRecorder> MockUsageRecorder { get; }

    private Mock<OpenIdContext> MockContext { get; }

    private DefaultHttpContext HttpContext { get; } = new();

    private TenantUsageEndpointFilter Filter { get; }

    public TenantUsageEndpointFilterTests()
    {
        MockUsageRecorder = CreateStrictMock<ITenantUsageRecorder>();
        MockContext = CreateStrictMock<OpenIdContext>();
        Filter = new TenantUsageEndpointFilter(MockUsageRecorder.Object);
    }

    #region Scaffolding

    private void SetupFeature()
    {
        var mockFeature = CreateStrictMock<IOpenIdContextFeature>();
        mockFeature.Setup(x => x.OpenIdContext).Returns(MockContext.Object).Verifiable();
        HttpContext.Features.Set(mockFeature.Object);
    }

    private void SetupTenant()
    {
        var mockTeam = CreateStrictMock<OpenIdTeam>();
        mockTeam.Setup(x => x.Path).Returns(TeamPath).Verifiable();
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns(TenantId).Verifiable();
        mockTenant.Setup(x => x.Team).Returns(mockTeam.Object).Verifiable();
        MockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
    }

    private ValueTask<object?> InvokeAsync(
        EndpointFilterDelegate next,
        CancellationToken cancellationToken
    )
    {
        HttpContext.RequestAborted = cancellationToken;
        return Filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(HttpContext), next);
    }

    #endregion

    #region InvokeAsync Tests

    [Fact]
    public async Task InvokeAsync_WithoutAnOpenIdContext_RunsTheEndpointWithoutRecording()
    {
        var expected = new object();

        var result = await InvokeAsync(
            _ =>
            {
                RateLimitRequestState.Get(HttpContext).UsageMeters.Add(TenantUsageMeters.Requests);
                return ValueTask.FromResult<object?>(expected);
            },
            CancellationToken.None
        );

        Assert.Same(expected, result);
    }

    [Fact]
    public async Task InvokeAsync_WhenEveryStageAdmits_RecordsTheUsageMetersAfterTheEndpoint()
    {
        SetupFeature();
        SetupTenant();
        // The gate's request stage added its meter before the endpoint ran.
        RateLimitRequestState.Get(HttpContext).UsageMeters.Add(TenantUsageMeters.Requests);
        MockUsageRecorder
            .Setup(x => x.Record(TeamPath, TenantId, TenantUsageMeters.Requests))
            .Verifiable();
        MockUsageRecorder
            .Setup(x => x.Record(TeamPath, TenantId, TenantUsageMeters.TokenRequests))
            .Verifiable();
        var expected = new object();

        var result = await InvokeAsync(
            _ =>
            {
                // The usage is recorded only once the endpoint has run.
                MockUsageRecorder.Verify(
                    x => x.Record(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
                    Times.Never
                );
                // A stage inside the endpoint adds its meters to the same request state.
                RateLimitRequestState
                    .Get(HttpContext)
                    .UsageMeters.Add(TenantUsageMeters.TokenRequests);
                return ValueTask.FromResult<object?>(expected);
            },
            CancellationToken.None
        );

        Assert.Same(expected, result);
    }

    [Fact]
    public async Task InvokeAsync_WhenAStageInsideTheEndpointRefuses_RecordsNoUsage()
    {
        // The filter never reads the context of a refused request.
        HttpContext.Features.Set(CreateStrictMock<IOpenIdContextFeature>().Object);
        RateLimitRequestState.Get(HttpContext).UsageMeters.Add(TenantUsageMeters.Requests);
        var expected = new object();

        var result = await InvokeAsync(
            _ =>
            {
                // A stage inside the endpoint refused the request, so it is not the tenant's usage.
                RateLimitRequestState.Get(HttpContext).IsRefused = true;
                return ValueTask.FromResult<object?>(expected);
            },
            CancellationToken.None
        );

        Assert.Same(expected, result);
    }

    #endregion
}
