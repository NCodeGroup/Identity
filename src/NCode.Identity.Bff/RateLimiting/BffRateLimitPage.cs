// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Microsoft.AspNetCore.Http;
using NCode.Buffers;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.Bff.RateLimiting;

/// <summary>
/// Writes the page that answers a page navigation the <c>bff</c> surface refuses: a static page that tells the user how
/// many seconds to wait, under a content security policy that allows nothing, with the security headers every page the
/// server writes carries. The gate sets the status code and the <c>Retry-After</c> header before the page is written,
/// and a <c>HEAD</c> request gets the headers and no body.
/// </summary>
/// <param name="retryAfter">How long the user waits before retrying.</param>
internal sealed class BffRateLimitPage(TimeSpan retryAfter) : IResult
{
    /// <summary>
    /// The content type of the page.
    /// </summary>
    private const string ContentType = "text/html; charset=utf-8";

    /// <summary>
    /// The placeholder of the page that stands for the whole seconds the user waits.
    /// </summary>
    private const string SecondsPlaceholder = "{seconds}";

    /// <summary>
    /// The page, whose one placeholder, <see cref="SecondsPlaceholder"/>, is the whole seconds the user waits.
    /// </summary>
    private const string PageTemplate =
        "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Too Many Requests</title></head><body><h1>Too Many Requests</h1><p>Too many requests came from your browser or your network. Try again in {seconds} second(s).</p></body></html>";

    /// <summary>
    /// Gets the content security policy of the page, which lists no directive, so the page allows nothing:
    /// <c>default-src</c>, <c>base-uri</c>, <c>form-action</c> and <c>frame-ancestors</c> are all <c>'none'</c>.
    /// </summary>
    private static HtmlPageSecurityPolicy Policy { get; } = new();

    /// <summary>
    /// Gets how long the user waits before retrying.
    /// </summary>
    public TimeSpan RetryAfter { get; } = retryAfter;

    /// <summary>
    /// Gets the page's text, which tells the user the whole seconds to wait, as <c>Retry-After</c> counts them.
    /// </summary>
    /// <param name="retryAfter">How long the user waits before retrying.</param>
    /// <returns>The page's HTML.</returns>
    internal static string GetPage(TimeSpan retryAfter)
    {
        var seconds = RetryAfterProblem.GetWaitSeconds(retryAfter);
        var text = seconds.ToString(CultureInfo.InvariantCulture);
        return PageTemplate.Replace(SecondsPlaceholder, text, StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var response = httpContext.Response;
        response.SetHtmlPageSecurity(Policy);
        response.ContentType = ContentType;

        if (HttpMethods.IsHead(httpContext.Request.Method))
            return Task.CompletedTask;

        var page = GetPage(RetryAfter);
        return response.WriteAsync(page, SecureEncoding.UTF8, httpContext.RequestAborted);
    }
}
