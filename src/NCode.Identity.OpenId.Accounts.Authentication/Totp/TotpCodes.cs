// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Accounts.Authentication.Totp;

/// <summary>
/// Computes the codes of RFC 6238 and finds the time step that a presented code belongs to.
/// </summary>
// See ADR-1567. HMAC-SHA-1 is the algorithm that authenticator apps implement; RFC 6238 relies on HMAC, which the
// collisions of SHA-1 do not weaken.
internal static class TotpCodes
{
    /// <summary>
    /// The number of time steps before and after the current one whose codes are accepted, for a clock that is off and
    /// a code that is typed as its step ends.
    /// </summary>
    public const int AcceptedDrift = 1;

    /// <summary>
    /// The largest number of digits a code can have, which RFC 4226 takes from a 31-bit number.
    /// </summary>
    private const int MaxDigits = 9;

    /// <summary>
    /// The mask that takes the offset of the truncated hash from the last byte of the hash (RFC 4226 §5.3).
    /// </summary>
    private const int OffsetMask = 0x0F;

    /// <summary>
    /// Gets the time step that an instant belongs to, counted from the Unix epoch.
    /// </summary>
    /// <param name="period">The number of seconds of a time step.</param>
    /// <param name="instant">The instant.</param>
    /// <returns>The time step.</returns>
    public static long GetStep(int period, DateTimeOffset instant) =>
        instant.ToUnixTimeSeconds() / period;

    /// <summary>
    /// Computes the code of a time step.
    /// </summary>
    /// <param name="algorithm">The name of the HMAC algorithm, one of the <see cref="TotpAlgorithms"/>.</param>
    /// <param name="digits">The number of digits of the code.</param>
    /// <param name="secret">The secret the authenticator app holds.</param>
    /// <param name="step">The time step.</param>
    /// <returns>The code as a number, whose text has leading zeros.</returns>
    /// <exception cref="NotSupportedException">The algorithm is not one of the
    /// <see cref="TotpAlgorithms"/>.</exception>
    [SuppressMessage(
        "Security",
        "CA5350",
        Justification = "RFC 6238 defines a code with HMAC-SHA-1, and authenticator apps implement no other algorithm (ADR-1567)."
    )]
    public static int Compute(string algorithm, int digits, ReadOnlySpan<byte> secret, long step)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(digits);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(digits, MaxDigits);

        Span<byte> message = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(message, step);

        Span<byte> hash = stackalloc byte[HMACSHA512.HashSizeInBytes];
        using var hashLifetime = hash.GetSecureLifetime();
        var hashLength = algorithm switch
        {
            TotpAlgorithms.Sha1 => HMACSHA1.HashData(secret, message, hash),
            TotpAlgorithms.Sha256 => HMACSHA256.HashData(secret, message, hash),
            TotpAlgorithms.Sha512 => HMACSHA512.HashData(secret, message, hash),
            _ => throw new NotSupportedException(
                $"The TOTP algorithm '{algorithm}' is not supported."
            ),
        };

        // The dynamic truncation of RFC 4226 §5.3.
        var offset = hash[hashLength - 1] & OffsetMask;
        var truncated = BinaryPrimitives.ReadInt32BigEndian(hash[offset..]) & int.MaxValue;
        var modulus = 1;
        for (var digit = 0; digit < digits; digit++)
            modulus *= 10;

        return truncated % modulus;
    }

    /// <summary>
    /// Reads a code as the end user typed it: its digits, with white space between them or around them, as
    /// authenticator apps show a code in groups.
    /// </summary>
    /// <param name="text">The text the end user typed.</param>
    /// <param name="digits">The number of digits a code has.</param>
    /// <param name="code">The code as a number, when the text is a code.</param>
    /// <returns><see langword="true"/> when the text holds exactly the digits of a code.</returns>
    public static bool TryParse(ReadOnlySpan<char> text, int digits, out int code)
    {
        code = 0;
        var count = 0;
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
                continue;

            if (!char.IsAsciiDigit(character) || count == digits)
            {
                code = 0;
                return false;
            }

            code = (code * 10) + (character - '0');
            count++;
        }

        if (count == digits)
            return true;

        code = 0;
        return false;
    }

    /// <summary>
    /// Finds the time step that a presented code belongs to among the current one and its neighbors. Every step is
    /// compared, and each in constant time.
    /// </summary>
    /// <param name="data">The data of the credential: its parameters and the step it accepted last.</param>
    /// <param name="secret">The secret of the credential.</param>
    /// <param name="code">The presented code.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The matching step that is later than the last accepted one, or <see langword="null"/> when none
    /// is.</returns>
    public static long? FindStep(
        TotpCredentialData data,
        ReadOnlySpan<byte> secret,
        int code,
        DateTimeOffset now
    )
    {
        Span<byte> presented = stackalloc byte[sizeof(int)];
        Span<byte> expected = stackalloc byte[sizeof(int)];
        using var presentedLifetime = presented.GetSecureLifetime();
        using var expectedLifetime = expected.GetSecureLifetime();
        BinaryPrimitives.WriteInt32BigEndian(presented, code);

        long? found = null;
        var current = GetStep(data.Period, now);
        for (var step = current - AcceptedDrift; step <= current + AcceptedDrift; step++)
        {
            var computed = Compute(data.Algorithm, data.Digits, secret, step);
            BinaryPrimitives.WriteInt32BigEndian(expected, computed);
            var matches = CryptographicOperations.FixedTimeEquals(presented, expected);
            if (matches && step > data.LastAcceptedStep)
                found = step;
        }

        return found;
    }
}
