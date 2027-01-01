// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the form rules of the domain of an email address, which a connection's claim mapping lists and the address
/// a provider asserts is compared with.
/// </summary>
// See ADR-1564.
internal static class EmailDomains
{
    // The characters that only a quoted local part, a display name, a comment or a list of addresses can hold.
    private const string Specials = "@,;:<>()[]\\\"";

    private static IdnMapping IdnMapping { get; } = new() { UseStd3AsciiRules = true };

    /// <summary>
    /// Gets a domain name in its one comparable form, ASCII-compatible and lower-case.
    /// </summary>
    /// <param name="domain">The domain name, which can be internationalized.</param>
    /// <param name="normalizedDomain">When this method returns <see langword="true"/>, the comparable form.</param>
    /// <returns><see langword="true"/> when the value is one domain name; <see langword="false"/> when it is anything
    /// else, such as an IP address, a wildcard or a name that ends with a dot.</returns>
    public static bool TryNormalize(string domain, [NotNullWhen(true)] out string? normalizedDomain)
    {
        normalizedDomain = null;
        if (domain.Length == 0)
        {
            return false;
        }

        string asciiDomain;
        try
        {
            asciiDomain = IdnMapping.GetAscii(domain);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (asciiDomain.EndsWith('.') || Uri.CheckHostName(asciiDomain) != UriHostNameType.Dns)
        {
            return false;
        }

        normalizedDomain = asciiDomain.ToLowerInvariant();
        return true;
    }

    /// <summary>
    /// Gets the domain of a value that is one email address and nothing more.
    /// </summary>
    /// <param name="address">The value a provider asserted.</param>
    /// <param name="normalizedDomain">When this method returns <see langword="true"/>, the address's domain in its
    /// comparable form.</param>
    /// <returns><see langword="true"/> when the value is one address with an unquoted local part; otherwise,
    /// <see langword="false"/>.</returns>
    public static bool TryGetDomain(
        string address,
        [NotNullWhen(true)] out string? normalizedDomain
    )
    {
        normalizedDomain = null;
        var separatorIndex = address.LastIndexOf('@');
        if (separatorIndex <= 0)
        {
            return false;
        }

        foreach (var character in address.AsSpan(0, separatorIndex))
        {
            if (
                char.IsWhiteSpace(character)
                || char.IsControl(character)
                || Specials.Contains(character)
            )
            {
                return false;
            }
        }

        var domain = address[(separatorIndex + 1)..];
        return TryNormalize(domain, out normalizedDomain);
    }
}
