// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.OpenId.Authentication.Endpoints;

/// <summary>
/// The <see cref="IEndpointGate"/> that answers every request with the <c>x-fapi-interaction-id</c> header (FAPI 1.0
/// Part 1 §6.2.1-11): the value the client sent when it is a UUID (RFC 4122), and a new UUID otherwise. The header is
/// set before the gates after it and the endpoint run, so a refusal, a success and an error alike carry it.
/// </summary>
// See ADR-1498.
internal sealed class FapiInteractionIdGate : IEndpointGate
{
    /// <summary>
    /// The name of the request and response header that carries the interaction identifier.
    /// </summary>
    public const string HeaderName = "x-fapi-interaction-id";

    /// <summary>
    /// The format of a UUID in its canonical hyphenated form.
    /// </summary>
    private const string UuidFormat = "D";

    /// <inheritdoc />
    public ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var requested = httpContext.Request.Headers[HeaderName].ToString();

        var interactionId = Guid.TryParseExact(requested, UuidFormat, out _)
            ? requested
            : Guid.NewGuid().ToString(UuidFormat);

        httpContext.Response.Headers[HeaderName] = interactionId;

        return ValueTask.FromResult<IResult?>(null);
    }
}
