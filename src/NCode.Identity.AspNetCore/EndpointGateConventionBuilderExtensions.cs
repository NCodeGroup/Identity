// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Provides extension methods that add an <see cref="IEndpointGate"/> to an endpoint or a route group.
/// </summary>
// See ADR-1520.
[PublicAPI]
public static class EndpointGateConventionBuilderExtensions
{
    /// <summary>
    /// Gets the endpoint metadata marker that records that an endpoint's request delegate is already wrapped, so the
    /// conventions of a group, a route and each of their gates wrap it once.
    /// </summary>
    private static object GatesApplied { get; } = new();

    /// <summary>
    /// Wraps the request delegate of an endpoint once, with every gate in metadata order. Minimal APIs bind an
    /// endpoint's parameters inside its request delegate, so each gate runs before the binding. A group's gates precede
    /// a route's because a group's conventions add their metadata first. The gates are read from the endpoint's
    /// metadata when it serves its first request, once every convention has run, so a gate that a later convention adds
    /// runs too.
    /// </summary>
    /// <param name="endpointBuilder">The <see cref="EndpointBuilder"/> of the endpoint to wrap.</param>
    private static void ApplyGates(EndpointBuilder endpointBuilder)
    {
        var metadata = endpointBuilder.Metadata;
        if (metadata.Contains(GatesApplied) || !metadata.OfType<EndpointGateMetadata>().Any())
        {
            return;
        }

        var next =
            endpointBuilder.RequestDelegate
            ?? throw new InvalidOperationException("The endpoint has no request delegate to gate.");

        metadata.Add(GatesApplied);
        var gates = new Lazy<EndpointGateMetadata[]>(() =>
            [.. metadata.OfType<EndpointGateMetadata>()]
        );
        endpointBuilder.RequestDelegate = httpContext =>
            InvokeAsync(gates.Value, next, httpContext, httpContext.RequestAborted).AsTask();
    }

    /// <summary>
    /// Determines whether a convention builder runs the conventions that
    /// <see cref="IEndpointConventionBuilder.Finally"/> registers. A builder that leaves the method to the interface's
    /// default, which throws, such as YARP's <c>ReverseProxyConventionBuilder</c>, runs only the conventions
    /// <see cref="IEndpointConventionBuilder.Add"/> registers, and builds its endpoint with its request delegate before
    /// it runs them.
    /// </summary>
    /// <param name="builder">The convention builder.</param>
    /// <returns><see langword="true"/> when the builder implements <see cref="IEndpointConventionBuilder.Finally"/>;
    /// otherwise, <see langword="false"/>.</returns>
    private static bool RunsFinallyConventions(IEndpointConventionBuilder builder)
    {
        var map = builder.GetType().GetInterfaceMap(typeof(IEndpointConventionBuilder));
        var index = Array.FindIndex(
            map.InterfaceMethods,
            static method => method.Name == nameof(IEndpointConventionBuilder.Finally)
        );
        return index >= 0
            && map.TargetMethods[index].DeclaringType != typeof(IEndpointConventionBuilder);
    }

    /// <summary>
    /// Runs each gate in order, each created from the request's services, and answers with the first result a gate
    /// returns. Runs the endpoint when no gate returns a result.
    /// </summary>
    /// <param name="gates">The gates to run, in order.</param>
    /// <param name="next">The request delegate of the endpoint.</param>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the request.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>A <see cref="ValueTask"/> that completes when the request has been handled.</returns>
    private static async ValueTask InvokeAsync(
        IReadOnlyList<EndpointGateMetadata> gates,
        RequestDelegate next,
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        foreach (var metadata in gates)
        {
            var gate = metadata.Create(httpContext.RequestServices);
            var result = await gate.InvokeAsync(httpContext, cancellationToken);
            if (result is null)
            {
                continue;
            }

            await result.ExecuteAsync(httpContext);
            return;
        }

        await next(httpContext);
    }

    /// <summary>
    /// Creates the factory that creates a gate from the services of a request: it resolves an interface from them, and
    /// activates a class with its constructor's services.
    /// </summary>
    /// <typeparam name="TGate">The type of the gate, or an interface that the request's services resolve.</typeparam>
    /// <returns>The factory that creates the gate.</returns>
    private static Func<IServiceProvider, IEndpointGate> CreateGateFactory<TGate>()
        where TGate : class, IEndpointGate
    {
        if (typeof(TGate).IsInterface)
            return static serviceProvider => serviceProvider.GetRequiredService<TGate>();

        var factory = ActivatorUtilities.CreateFactory<TGate>(Type.EmptyTypes);
        return serviceProvider => factory(serviceProvider, null);
    }

    /// <param name="builder">The <see cref="IEndpointConventionBuilder"/> instance.</param>
    /// <typeparam name="TBuilder">The type of the <see cref="IEndpointConventionBuilder"/> instance.</typeparam>
    extension<TBuilder>(TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        /// <summary>
        /// Adds an <see cref="IEndpointGate"/> to the <see cref="IEndpointConventionBuilder"/>. The gate runs before
        /// minimal APIs bind the endpoint's parameters and before its endpoint filters, a group's gates run before a
        /// route's, and each gate is created for each request from the request's services. A gate whose type is an
        /// interface is resolved from the request's services, so a package adds a gate that another package implements
        /// and registers. A builder that runs no <see cref="IEndpointConventionBuilder.Finally"/> conventions, such as
        /// YARP's <c>MapReverseProxy()</c>, gates its endpoints the same way, in the order the gates are added.
        /// </summary>
        /// <typeparam name="TGate">The type of the <see cref="IEndpointGate"/> to run, or an interface that the
        /// request's services resolve.</typeparam>
        /// <returns>The <see cref="IEndpointConventionBuilder"/> instance for method chaining.</returns>
        public TBuilder AddEndpointGate<TGate>()
            where TGate : class, IEndpointGate
        {
            ArgumentNullException.ThrowIfNull(builder);

            var create = CreateGateFactory<TGate>();
            var metadata = new EndpointGateMetadata(create);
            builder.Add(endpointBuilder => endpointBuilder.Metadata.Add(metadata));

            // A builder that runs no Finally conventions has its request delegate before its conventions run, so its
            // gates wrap the delegate in a convention of their own.
            if (RunsFinallyConventions(builder))
                builder.Finally(ApplyGates);
            else
                builder.Add(ApplyGates);

            return builder;
        }
    }
}
