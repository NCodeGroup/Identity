// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.Endpoints;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Results;
using NCode.Identity.OpenId.Settings;

namespace NCode.Identity.OpenId.Authentication.Admission;

/// <summary>
/// The <see cref="IEndpointGate"/>, on the OpenID endpoint group after the environment gate and before the rate-limit
/// gate, that sheds a metered request with <c>503 Service Unavailable</c> when this replica's in-flight requests fill
/// the share of its capacity the request's tenant may fill, before any rate limit counts it. A shed request is neither
/// handled, audited nor recorded as usage. An admitted request holds its place until its response completes.
/// </summary>
/// <param name="admissionGate">The replica's request admission gate.</param>
/// <param name="optionsAccessor">The accessor of the <see cref="AdmissionOptions"/>.</param>
/// <param name="metrics">The metrics a shed request is counted in.</param>
// See ADR-1523.
internal sealed class AdmissionEndpointGate(
    IRequestAdmissionGate admissionGate,
    IOptions<AdmissionOptions> optionsAccessor,
    AuthenticationMetrics metrics
) : IEndpointGate
{
    /// <summary>
    /// Gets the replica's request admission gate.
    /// </summary>
    private IRequestAdmissionGate AdmissionGate { get; } = admissionGate;

    /// <summary>
    /// Gets the accessor of the <see cref="AdmissionOptions"/>.
    /// </summary>
    private IOptions<AdmissionOptions> OptionsAccessor { get; } = optionsAccessor;

    /// <summary>
    /// Gets the metrics a shed request is counted in.
    /// </summary>
    private AuthenticationMetrics Metrics { get; } = metrics;

    /// <inheritdoc />
    public ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        // The environment gate publishes the context; without it the request never entered the OpenID pipeline.
        var feature = httpContext.Features.Get<IOpenIdContextFeature>();
        if (feature is null)
            return ValueTask.FromResult<IResult?>(null);

        // Discovery and JWKS are unmetered: they are never counted and never shed.
        var isMetered =
            httpContext.GetEndpoint()?.Metadata.GetMetadata<IOpenIdEndpointMeteredMetadata>()
            is not { IsMetered: false };
        if (!isMetered)
            return ValueTask.FromResult<IResult?>(null);

        var openIdContext = feature.OpenIdContext;
        var settings = openIdContext.Tenant.SettingsProvider.Collection;
        var capacityPercent = settings.TryGetValue(
            OpenIdSettingKeys.AdmissionCapacityPercent,
            out var percent
        )
            ? percent
            : AdmissionCapacity.FullPercent;

        if (!AdmissionGate.TryEnter(capacityPercent))
        {
            var environmentType = settings.GetValue(OpenIdSettingKeys.EnvironmentType);
            Metrics.RequestShed(environmentType);
            var result = AdmissionErrors
                .Shed(openIdContext, OptionsAccessor.Value.RetryAfter)
                .AsHttpResult();
            return ValueTask.FromResult<IResult?>(result);
        }

        // The place is released once the response completes, after the endpoint and its result have run.
        var lease = new AdmissionLease(AdmissionGate);
        httpContext.Response.RegisterForDispose(lease);
        return ValueTask.FromResult<IResult?>(null);
    }
}
