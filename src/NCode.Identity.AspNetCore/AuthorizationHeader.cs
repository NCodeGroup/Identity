// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Reads the scheme and the credentials of a request's <c>Authorization</c> header (RFC 9110 §11.6.2), so every reader
/// of the header parses it by one rule. The header must have one value: the scheme name, one or more spaces and the
/// credentials. The scheme name matches without regard to case (RFC 9110 §11.1), and the credentials are trimmed.
/// </summary>
[PublicAPI]
public static class AuthorizationHeader
{
    private const char Separator = ' ';

    /// <summary>
    /// Determines whether the <c>Authorization</c> header of a request names a scheme, with or without credentials.
    /// </summary>
    /// <param name="request">The <see cref="HttpRequest"/>.</param>
    /// <param name="scheme">The authentication scheme, such as <c>Basic</c>, <c>Bearer</c> or <c>DPoP</c>.</param>
    /// <returns>
    /// <see langword="true"/> when the header has one value whose scheme is <paramref name="scheme"/>; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    public static bool HasScheme(HttpRequest request, string scheme)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(scheme);

        return TryReadValue(request, out var value) && StartsWithScheme(value.Span, scheme);
    }

    /// <summary>
    /// Reads the credentials of the <c>Authorization</c> header of a request when the header names a scheme, without
    /// copying them.
    /// </summary>
    /// <param name="request">The <see cref="HttpRequest"/>.</param>
    /// <param name="scheme">The authentication scheme, such as <c>Basic</c>, <c>Bearer</c> or <c>DPoP</c>.</param>
    /// <param name="credentials">When this method returns <see langword="true"/>, the non-empty credentials.</param>
    /// <returns>
    /// <see langword="true"/> when the header has one value that names <paramref name="scheme"/>, a space and non-empty
    /// credentials; otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryReadCredentials(
        HttpRequest request,
        string scheme,
        out ReadOnlyMemory<char> credentials
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(scheme);

        if (
            TryReadValue(request, out var value)
            && value.Length > scheme.Length
            && StartsWithScheme(value.Span, scheme)
            && value.Span[scheme.Length] == Separator
        )
        {
            var trimmed = value[(scheme.Length + 1)..].Trim();
            if (!trimmed.IsEmpty)
            {
                credentials = trimmed;
                return true;
            }
        }

        credentials = ReadOnlyMemory<char>.Empty;
        return false;
    }

    /// <summary>
    /// Reads the access token of the <c>Authorization</c> header of a request when the header names a token scheme,
    /// such as <c>Bearer</c> (RFC 6750 §2.1) or <c>DPoP</c> (RFC 9449 §7.1).
    /// </summary>
    /// <param name="request">The <see cref="HttpRequest"/>.</param>
    /// <param name="scheme">The authentication scheme, such as <c>Bearer</c> or <c>DPoP</c>.</param>
    /// <param name="token">When this method returns <see langword="true"/>, the non-empty access token.</param>
    /// <returns>
    /// <see langword="true"/> when the header has one value that names <paramref name="scheme"/>, a space and a
    /// non-empty token; otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryReadToken(
        HttpRequest request,
        string scheme,
        [NotNullWhen(true)] out string? token
    )
    {
        if (TryReadCredentials(request, scheme, out var credentials))
        {
            token = credentials.ToString();
            return true;
        }

        token = null;
        return false;
    }

    /// <summary>
    /// Reads the one value of the <c>Authorization</c> header of a request.
    /// </summary>
    /// <param name="request">The <see cref="HttpRequest"/>.</param>
    /// <param name="value">When this method returns <see langword="true"/>, the header's value.</param>
    /// <returns>
    /// <see langword="true"/> when the header has exactly one value; otherwise, <see langword="false"/>.
    /// </returns>
    private static bool TryReadValue(HttpRequest request, out ReadOnlyMemory<char> value)
    {
        var values = request.Headers.Authorization;
        if (values.Count == 1 && values[0] is { } text)
        {
            value = text.AsMemory();
            return true;
        }

        value = ReadOnlyMemory<char>.Empty;
        return false;
    }

    /// <summary>
    /// Determines whether a header value starts with a scheme that the end of the value or a space follows.
    /// </summary>
    /// <param name="value">The header value.</param>
    /// <param name="scheme">The authentication scheme.</param>
    /// <returns>
    /// <see langword="true"/> when the value's scheme is <paramref name="scheme"/>, compared without regard to case;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private static bool StartsWithScheme(ReadOnlySpan<char> value, string scheme) =>
        value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
        && (value.Length == scheme.Length || value[scheme.Length] == Separator);
}
