// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Metrics;

namespace NCode.Identity.OpenId.Authentication.Metrics;

/// <summary>
/// The <see cref="IEndpointGate"/>, first on the OpenID endpoint group, that tags the request's
/// <c>http.server.request.duration</c> measurement with the endpoint's registered name, which stays stable when an
/// operator remaps routes or changes how tenants are routed. It runs before every other gate, so a request a later gate
/// refuses is tagged too.
/// </summary>
// See ADR-1197.
internal sealed class OpenIdMetricsGate : IEndpointGate
{
    /// <inheritdoc />
    public ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var endpointName = httpContext
            .GetEndpoint()
            ?.Metadata.GetMetadata<IEndpointNameMetadata>()
            ?.EndpointName;
        if (endpointName is not null)
            OpenIdMetricAttributes.Add(httpContext, OpenIdMetricAttributes.Endpoint, endpointName);

        return ValueTask.FromResult<IResult?>(null);
    }
}
