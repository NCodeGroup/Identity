// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using NCode.Identity.OpenId.Client.Metrics;
using NCode.Identity.OpenId.Client.Options;
using Polly;
using Polly.Retry;
using Polly.Timeout;

namespace NCode.Identity.OpenId.Client.Http;

/// <summary>
/// Holds the resilience pipelines that bound a request to an OpenID Provider and selects the one that fits a request. A
/// request that is safe to resend — a GET or HEAD without a body or a DPoP proof, while retries are turned on — runs
/// through the total timeout, a bounded and jittered retry, and a per-attempt timeout; any other request runs through
/// the total timeout only, so it is never sent twice. The upstream retry never resends after a connection or
/// name-resolution error, the error with which the forgery guard refuses an address. Each transport has its own bounds:
/// the host's are the root options' timeouts and the upstream's are those of
/// <see cref="OpenIdClientOptions.Upstream"/>.
/// </summary>
/// <param name="options">The <see cref="OpenIdClientOptions"/> that hold the limits.</param>
/// <param name="metrics">The <see cref="ProviderMetrics"/> that count the retries and the timeouts.</param>
// See ADR-1336.
internal sealed class ProviderResiliencePipelines(
    IOptions<OpenIdClientOptions> options,
    ProviderMetrics metrics
)
{
    /// <summary>
    /// Gets the pipeline of a request that is safe to resend on the host transport: the root options' timeouts and a
    /// bounded retry.
    /// </summary>
    private ResiliencePipeline<HttpResponseMessage> HostRetrying { get; } =
        Build(
            options.Value,
            isUpstream: false,
            options.Value.MaxRetryAttempts,
            options.Value.TotalTimeout,
            options.Value.AttemptTimeout,
            metrics
        );

    /// <summary>
    /// Gets the pipeline of any other request on the host transport: the root options' timeouts and no retry.
    /// </summary>
    private ResiliencePipeline<HttpResponseMessage> HostBounded { get; } =
        Build(
            options.Value,
            isUpstream: false,
            maxRetryAttempts: 0,
            options.Value.TotalTimeout,
            options.Value.AttemptTimeout,
            metrics
        );

    /// <summary>
    /// Gets the pipeline of a request that is safe to resend on the upstream transport: the timeouts of
    /// <see cref="OpenIdClientOptions.Upstream"/> and a bounded retry.
    /// </summary>
    private ResiliencePipeline<HttpResponseMessage> UpstreamRetrying { get; } =
        Build(
            options.Value,
            isUpstream: true,
            options.Value.MaxRetryAttempts,
            options.Value.Upstream.TotalTimeout,
            options.Value.Upstream.AttemptTimeout,
            metrics
        );

    /// <summary>
    /// Gets the pipeline of any other request on the upstream transport: the timeouts of
    /// <see cref="OpenIdClientOptions.Upstream"/> and no retry.
    /// </summary>
    private ResiliencePipeline<HttpResponseMessage> UpstreamBounded { get; } =
        Build(
            options.Value,
            isUpstream: true,
            maxRetryAttempts: 0,
            options.Value.Upstream.TotalTimeout,
            options.Value.Upstream.AttemptTimeout,
            metrics
        );

    /// <summary>
    /// Selects the pipeline that bounds <paramref name="request"/> on <paramref name="transport"/>.
    /// </summary>
    /// <param name="request">The request that is about to be sent.</param>
    /// <param name="transport">The transport of the request, one of <see cref="OpenIdClientTransports"/>.</param>
    /// <returns>The pipeline that runs the request.</returns>
    public ResiliencePipeline<HttpResponseMessage> Select(
        HttpRequestMessage request,
        string transport
    )
    {
        ProviderTransports.ThrowIfUnknown(transport, nameof(transport));

        var isRetryable = IsRetryable(request);
        if (ProviderTransports.IsUpstream(transport))
            return isRetryable ? UpstreamRetrying : UpstreamBounded;

        return isRetryable ? HostRetrying : HostBounded;
    }

    /// <summary>
    /// Determines whether <paramref name="request"/> may be sent again after a failed attempt. A request with a body is
    /// never resent, because a body's content may be a stream that one attempt consumes. A DPoP proof carries a
    /// <c>jti</c> that is single-use (RFC 9449 §11.1), so a request that carries one is never resent either.
    /// </summary>
    /// <param name="request">The request that is about to be sent.</param>
    /// <returns>
    /// <c>true</c> when the request is a GET or HEAD without a body and without a DPoP proof; otherwise, <c>false</c>.
    /// </returns>
    internal static bool IsRetryable(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var isSafeMethod = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head;
        return isSafeMethod
            && request.Content is null
            && !request.Headers.Contains(OpenIdProtocol.DPoP.HeaderName);
    }

    /// <summary>
    /// Determines whether the outcome of an attempt is transient and may be retried: a failed request, a request that
    /// the per-attempt timeout cancelled, or a 408, 429 or 5xx response. On the upstream transport a connection or
    /// name-resolution error is not transient, because the forgery guard refuses an address with one and refuses it
    /// again on every attempt; the host transport's provider is operator-configured and refuses connections while it
    /// restarts.
    /// </summary>
    /// <param name="outcome">The outcome of the attempt.</param>
    /// <param name="isUpstream">
    /// <see langword="true"/> when the attempt ran on the upstream transport, whose provider a tenant's connection
    /// names.
    /// </param>
    /// <returns><c>true</c> when the outcome is transient; otherwise, <c>false</c>.</returns>
    internal static bool IsTransient(Outcome<HttpResponseMessage> outcome, bool isUpstream)
    {
        if (
            isUpstream
            && outcome.Exception
                is HttpRequestException
                {
                    HttpRequestError: HttpRequestError.ConnectionError
                        or HttpRequestError.NameResolutionError,
                }
        )
        {
            return false;
        }

        if (outcome.Exception is HttpRequestException or TimeoutRejectedException)
            return true;

        if (outcome.Result is not { } response)
            return false;

        var statusCode = (int)response.StatusCode;
        return statusCode is 408 or 429 or >= 500;
    }

    /// <summary>
    /// Gets the bounded <c>error.type</c> of a failed attempt: the response's status code, <c>timeout</c> for an
    /// attempt that the per-attempt timeout cancelled, the <see cref="HttpRequestError"/> in snake case for a failed
    /// request, or <c>_OTHER</c>.
    /// </summary>
    /// <param name="outcome">The outcome of the attempt.</param>
    /// <returns>The error type.</returns>
    // NCode.Identity.OpenId.Authentication's GuardedResiliencePipelines.GetErrorType maps outcomes the same way; this
    // package cannot reference it (ADR-1285), so the two copies are kept in step, and both test suites pin the values.
    internal static string GetErrorType(Outcome<HttpResponseMessage> outcome)
    {
        if (outcome is { Result: { } response })
            return ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);

        if (outcome is { Exception: TimeoutRejectedException })
            return ProviderMetrics.TimeoutErrorType;

        if (outcome is { Exception: HttpRequestException exception })
        {
            var requestError = exception.HttpRequestError.ToString();
            return ToSnakeCase(requestError);
        }

        return ProviderMetrics.OtherErrorType;
    }

    private static string ToSnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 8);
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (char.IsUpper(character))
            {
                if (index > 0)
                    builder.Append('_');
                var lowerCharacter = char.ToLowerInvariant(character);
                builder.Append(lowerCharacter);
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static TimeoutStrategyOptions CreateTimeout(
        TimeSpan timeout,
        string scope,
        ProviderMetrics metrics
    ) =>
        new()
        {
            Timeout = timeout,
            OnTimeout = args =>
            {
                metrics.TimedOut(scope);
                return ValueTask.CompletedTask;
            },
        };

    private static ResiliencePipeline<HttpResponseMessage> Build(
        OpenIdClientOptions options,
        bool isUpstream,
        int maxRetryAttempts,
        TimeSpan totalTimeoutValue,
        TimeSpan attemptTimeoutValue,
        ProviderMetrics metrics
    )
    {
        var builder = new ResiliencePipelineBuilder<HttpResponseMessage>();
        var totalTimeout = CreateTimeout(
            totalTimeoutValue,
            ProviderMetrics.TotalTimeoutScope,
            metrics
        );
        builder.AddTimeout(totalTimeout);

        if (maxRetryAttempts > 0)
        {
            var retryOptions = new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = maxRetryAttempts,
                Delay = options.RetryDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = args =>
                {
                    var isTransient = IsTransient(args.Outcome, isUpstream);
                    return ValueTask.FromResult(isTransient);
                },
                OnRetry = args =>
                {
                    var errorType = GetErrorType(args.Outcome);
                    metrics.Retried(errorType);
                    args.Outcome.Result?.Dispose();
                    return ValueTask.CompletedTask;
                },
            };
            builder.AddRetry(retryOptions);
            var attemptTimeout = CreateTimeout(
                attemptTimeoutValue,
                ProviderMetrics.AttemptTimeoutScope,
                metrics
            );
            builder.AddTimeout(attemptTimeout);
        }

        return builder.Build();
    }
}
