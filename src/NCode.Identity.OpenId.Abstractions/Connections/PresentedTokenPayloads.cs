// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Reads the payload of a presented token before any connection has verified it.
/// </summary>
// See ADR-1565.
[PublicAPI]
public static class PresentedTokenPayloads
{
    /// <summary>
    /// A compact JWS has a header, a payload and a signature.
    /// </summary>
    private const int JwsSegmentCount = 3;

    /// <summary>
    /// The zero-based number of the payload segment of a compact JWS.
    /// </summary>
    private const int PayloadSegment = 1;

    /// <summary>
    /// Reads the payload of a compact JWS as a JSON object. The payload is not verified and serves only to choose a
    /// connection; a connection's keys verify the token before anything relies on it.
    /// </summary>
    /// <param name="token">The presented token.</param>
    /// <param name="payload">The payload when the token is a compact JWS whose payload is a JSON object.</param>
    /// <returns>
    /// <see langword="true"/> when the token has three segments and its payload is a base64url-encoded JSON object;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryReadUnverifiedPayload(string token, out JsonElement payload)
    {
        ArgumentNullException.ThrowIfNull(token);

        payload = default;

        Span<Range> ranges = stackalloc Range[JwsSegmentCount + 1];
        var span = token.AsSpan();
        var count = span.Split(ranges, '.');
        if (count != JwsSegmentCount)
            return false;

        var segment = span[ranges[PayloadSegment]];

        try
        {
            var length = BinaryTextEncoding.GetDecodedLength(
                segment.Length,
                BinaryTextFormat.Base64UrlStrict
            );
            using var lease = BufferFactory.Rent(length, isSensitive: false, out Span<byte> buffer);
            if (
                !BinaryTextEncoding.TryDecode(
                    segment,
                    BinaryTextFormat.Base64UrlStrict,
                    buffer,
                    out _
                )
            )
                return false;

            payload = JsonElement.Parse(buffer);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }

        return payload.ValueKind == JsonValueKind.Object;
    }
}
