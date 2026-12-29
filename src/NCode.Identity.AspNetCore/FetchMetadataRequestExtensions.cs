// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Provides the extension method that reads from a request's Fetch Metadata whether the request is a page navigation.
/// </summary>
// One reading of Sec-Fetch-Mode for every package that answers a navigation differently from a script's request: the
// interactive surface's rate-limit refusal and the BFF's reload page. Each caller states what a request without the
// header means to it. See ADR-1246 and ADR-1292.
[PublicAPI]
public static class FetchMetadataRequestExtensions
{
    /// <summary>
    /// The name of the Fetch Metadata request header that carries the request's mode.
    /// </summary>
    private const string SecFetchModeHeaderName = "Sec-Fetch-Mode";

    /// <summary>
    /// The <c>Sec-Fetch-Mode</c> value of a page navigation.
    /// </summary>
    private const string NavigateFetchMode = "navigate";

    /// <param name="request">The <see cref="HttpRequest"/> instance.</param>
    extension(HttpRequest request)
    {
        /// <summary>
        /// Determines from the <c>Sec-Fetch-Mode</c> request header whether the request is a page navigation:
        /// <see langword="true"/> when the header is <c>navigate</c>, compared ignoring case, <see langword="false"/>
        /// when it holds another mode, such as <c>cors</c> for a script's request, and <see langword="null"/> when the
        /// request carries no <c>Sec-Fetch-Mode</c>, as a client that sends no Fetch Metadata does. The caller decides
        /// what a request without the header means to it.
        /// </summary>
        /// <returns>Whether the request is a page navigation, or <see langword="null"/> when it carries no
        /// <c>Sec-Fetch-Mode</c>.</returns>
        public bool? IsNavigation()
        {
            ArgumentNullException.ThrowIfNull(request);

            var fetchMode = request.Headers[SecFetchModeHeaderName].ToString();
            if (fetchMode.Length == 0)
                return null;

            return string.Equals(fetchMode, NavigateFetchMode, StringComparison.OrdinalIgnoreCase);
        }
    }
}
