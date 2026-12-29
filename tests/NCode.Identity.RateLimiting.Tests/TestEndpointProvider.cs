// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.RateLimiting.Tests;

/// <summary>
/// An endpoint provider of a test that maps one <c>GET</c> endpoint at <see cref="Path"/>, which answers
/// <see cref="Body"/>.
/// </summary>
/// <param name="configure">The endpoint's own conventions, if any.</param>
internal sealed class TestEndpointProvider(Action<RouteHandlerBuilder>? configure = null)
    : IEndpointProvider
{
    /// <summary>
    /// The path of the endpoint, relative to its group.
    /// </summary>
    public const string Path = "/probe";

    /// <summary>
    /// The body the endpoint answers.
    /// </summary>
    public const string Body = "endpoint ran";

    /// <summary>
    /// Gets the endpoint's own conventions, if any.
    /// </summary>
    private Action<RouteHandlerBuilder>? Configure { get; } = configure;

    /// <inheritdoc />
    public void Map(IEndpointRouteBuilder endpoints)
    {
        var builder = endpoints.MapGet(Path, static () => Body);
        Configure?.Invoke(builder);
    }
}
