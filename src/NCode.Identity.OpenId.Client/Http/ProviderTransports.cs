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
    public static bool IsUpstream(string transport) =>
        string.Equals(transport, OpenIdClientTransports.Upstream, StringComparison.Ordinal);

    /// <summary>
    /// Throws when the transport is not one the client knows.
    /// </summary>
    public static void ThrowIfUnknown(string transport, string paramName)
    {
        if (!OpenIdClientTransports.IsKnown(transport))
            throw new ArgumentException("The transport is not known.", paramName);
    }

    /// <summary>
    /// Gets the name of the HTTP client that carries the calls of the transport.
    /// </summary>
    public static string GetHttpClientName(string transport) =>
        IsUpstream(transport)
            ? OpenIdClientDefaults.UpstreamHttpClientName
            : OpenIdClientDefaults.HttpClientName;

    /// <summary>
    /// Determines whether the HTTP client of the name carries the upstream transport's calls.
    /// </summary>
    public static bool IsUpstreamHttpClient(string httpClientName) =>
        string.Equals(
            httpClientName,
            OpenIdClientDefaults.UpstreamHttpClientName,
            StringComparison.Ordinal
        );

    /// <summary>
    /// Creates the cache key of a document that is fetched over the transport from the address.
    /// </summary>
    public static string CreateCacheKey(string transport, string address) =>
        transport + "\n" + address;
}
