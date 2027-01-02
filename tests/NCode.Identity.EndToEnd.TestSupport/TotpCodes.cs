// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;

namespace NCode.Identity.EndToEnd.TestSupport;

/// <summary>
/// Computes the time-based one-time passwords of RFC 6238 that an authenticator app shows, so a test can finish the
/// enrollment and the sign-in that an account's setup key protects.
/// </summary>
public static class TotpCodes
{
    private const int StepSeconds = 30;
    private const int Digits = 6;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>
    /// Computes the six-digit code of HMAC-SHA-1 with 30-second steps for the instant.
    /// </summary>
    /// <param name="setupKey">The Base32 setup key, which may hold spaces.</param>
    /// <param name="now">The instant to compute the code for.</param>
    /// <returns>The six-digit code.</returns>
    public static string Compute(string setupKey, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setupKey);

        var secret = DecodeBase32(setupKey);
        var step = now.ToUnixTimeSeconds() / StepSeconds;
        var counter = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(counter);

        // RFC 6238's default algorithm is HMAC-SHA-1, which is what the sign-in's authenticator apps compute.
#pragma warning disable CA5350
        var hash = HMACSHA1.HashData(secret, counter);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0F;
        var number =
            (hash[offset] & 0x7F) << 24
            | hash[offset + 1] << 16
            | hash[offset + 2] << 8
            | hash[offset + 3];
        return (number % 1_000_000).ToString($"D{Digits}", CultureInfo.InvariantCulture);
    }

    private static byte[] DecodeBase32(string value)
    {
        var text = value.Replace(" ", string.Empty, StringComparison.Ordinal).TrimEnd('=');
        var bytes = new List<byte>(text.Length * 5 / 8);
        var buffer = 0;
        var bits = 0;
        foreach (var character in text)
        {
            var index = Base32Alphabet.IndexOf(
                char.ToUpperInvariant(character),
                StringComparison.Ordinal
            );
            if (index < 0)
                throw new FormatException(
                    $"The setup key holds the character '{character}', which is not Base32."
                );

            buffer = buffer << 5 | index;
            bits += 5;
            if (bits < 8)
                continue;

            bits -= 8;
            bytes.Add((byte)(buffer >> bits & 0xFF));
            buffer &= (1 << bits) - 1;
        }

        return [.. bytes];
    }
}
