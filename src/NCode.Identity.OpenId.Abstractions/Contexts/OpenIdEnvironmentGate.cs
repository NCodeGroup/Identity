// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Results;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Contexts;

/// <summary>
/// The shared <see cref="IEndpointGate"/> that materializes the OpenID request environment for every OpenID endpoint,
/// before minimal APIs bind the endpoint's parameters: it builds the <see cref="OpenIdContext"/> (the platform and the
/// resolved, settings/secrets-bearing tenant) and publishes it on the request as an
/// <see cref="IOpenIdContextFeature"/>, so the gates after it, such as the rate-limit gate that counts in the tenant's
/// scope, and the endpoint and its services retrieve it. A request whose tenant cannot be resolved is answered here,
/// before any endpoint work. The <see cref="OpenIdEnvironmentEndpointFilter"/> then opens the ambient tenant scope of
/// the published context around the endpoint.
/// </summary>
/// <remarks>
/// An exception that a registered <see cref="IOpenIdExceptionTranslator"/> answers while the context is created (such
/// as a tenant whose root key is unavailable, whose secrets cannot be unwrapped) is answered with that protocol error.
/// No context exists yet, so the error is not audited: the exception's owner logs and audits the outage.
/// </remarks>
/// <param name="openIdContextFactory">The factory that creates the request's <see cref="OpenIdContext"/>.</param>
/// <param name="openIdEnvironmentProvider">The provider of the OpenID environment a translated error is built
/// in.</param>
/// <param name="exceptionTranslators">The translators of the exceptions a package owns into protocol errors.</param>
// See ADR-1036, ADR-1246 and ADR-1428.
[PublicAPI]
public sealed class OpenIdEnvironmentGate(
    IOpenIdContextFactory openIdContextFactory,
    IOpenIdEnvironmentProvider openIdEnvironmentProvider,
    IEnumerable<IOpenIdExceptionTranslator> exceptionTranslators
) : IEndpointGate
{
    /// <summary>
    /// Gets the factory that creates the request's <see cref="OpenIdContext"/>.
    /// </summary>
    private IOpenIdContextFactory OpenIdContextFactory { get; } = openIdContextFactory;

    /// <summary>
    /// Gets the provider of the OpenID environment a translated error is built in.
    /// </summary>
    private IOpenIdEnvironmentProvider OpenIdEnvironmentProvider { get; } =
        openIdEnvironmentProvider;

    /// <summary>
    /// Gets the translators of the exceptions a package owns into protocol errors.
    /// </summary>
    private IOpenIdExceptionTranslator[] ExceptionTranslators { get; } = [.. exceptionTranslators];

    /// <inheritdoc />
    public async ValueTask<IResult?> InvokeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var mediator = httpContext.RequestServices.GetRequiredService<IMediator>();

        try
        {
            // The factory publishes the context on the request (an IOpenIdContextFeature) for endpoints to retrieve.
            await OpenIdContextFactory.CreateForRequestAsync(
                httpContext,
                mediator,
                cancellationToken
            );
        }
        catch (HttpResultException exception)
        {
            // An unresolvable tenant (unknown host/path) is reported as its mapped result (typically 404).
            return exception.HttpResult;
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException
                && ExceptionTranslators.TryTranslate(
                    OpenIdEnvironmentProvider.Get(),
                    exception,
                    out var error
                )
            )
        {
            // The tenant's context cannot be created (such as a root key that is unavailable), so the translator's
            // protocol error answers the request. No context exists to audit the error against.
            return error.AsHttpResult();
        }

        return null;
    }
}
