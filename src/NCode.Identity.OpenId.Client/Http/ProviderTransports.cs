// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Client.Http;

/// <summary>
/// Decides how a call to a provider travels for each transport.
/// </summary>
// See ADR-1563.
internal static class ProviderTransports
{
    /// <summary>
    /// Determines whether the transport is the upstream transport.
    /// </summary>
    /// <param name="transport">The name of the transport.</param>
    /// <returns><see langword="true"/> when the transport is the upstream transport.</returns>
    public static bool IsUpstream(string transport) =>
        string.Equals(transport, OpenIdClientTransports.Upstream, StringComparison.Ordinal);

    /// <summary>
    /// Throws when the transport is not one the client knows.
    /// </summary>
    /// <param name="transport">The name of the transport.</param>
    /// <param name="paramName">The name of the parameter that carried the transport, which the exception names.</param>
    /// <exception cref="ArgumentException">The transport is not one that <see cref="OpenIdClientTransports.IsKnown"/>
    /// accepts.</exception>
    public static void ThrowIfUnknown(string transport, string paramName)
    {
        if (!OpenIdClientTransports.IsKnown(transport))
            throw new ArgumentException("The transport is not known.", paramName);
    }

    /// <summary>
    /// Gets the name of the HTTP client that carries the calls of the transport.
    /// </summary>
    /// <param name="transport">The name of the transport.</param>
    /// <returns>The name of the upstream HTTP client for the upstream transport, else the host transport's.</returns>
    public static string GetHttpClientName(string transport) =>
        IsUpstream(transport)
            ? OpenIdClientDefaults.UpstreamHttpClientName
            : OpenIdClientDefaults.HttpClientName;

    /// <summary>
    /// Determines whether the HTTP client of the name carries the upstream transport's calls.
    /// </summary>
    /// <param name="httpClientName">The name of the HTTP client.</param>
    /// <returns><see langword="true"/> when the name is the upstream HTTP client's.</returns>
    public static bool IsUpstreamHttpClient(string httpClientName) =>
        string.Equals(
            httpClientName,
            OpenIdClientDefaults.UpstreamHttpClientName,
            StringComparison.Ordinal
        );

    /// <summary>
    /// Creates the cache key of a document that is fetched over the transport from the address.
    /// </summary>
    /// <param name="transport">The name of the transport that fetches the document.</param>
    /// <param name="address">The address the document is fetched from.</param>
    /// <returns>A key that differs for the same address fetched over another transport.</returns>
    public static string CreateCacheKey(string transport, string address) =>
        transport + "\n" + address;
}
