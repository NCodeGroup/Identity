// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;

/// <summary>
/// Generates the recovery codes of a set, reads a code as the end user typed it and finds it among the hashes of a set.
/// </summary>
// See ADR-1567.
internal static class RecoveryCodeSets
{
    /// <summary>
    /// The number of codes in a set.
    /// </summary>
    public const int CodeCount = 10;

    /// <summary>
    /// The number of characters of a code, without its hyphens.
    /// </summary>
    public const int CodeLength = 25;

    /// <summary>
    /// The characters a code is drawn from, which leave out the letters that look like digits or like each other.
    /// </summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>
    /// The number of characters in each group of a code.
    /// </summary>
    private const int GroupLength = 5;

    /// <summary>
    /// The number of characters of a code with its hyphens.
    /// </summary>
    private const int GroupedLength = CodeLength + (CodeLength / GroupLength) - 1;

    /// <summary>
    /// The number of characters of a set of codes, one per line.
    /// </summary>
    public const int IssuedLength = (CodeCount * GroupedLength) + CodeCount - 1;

    /// <summary>
    /// Generates a set of codes, each as five groups of five characters joined by hyphens.
    /// </summary>
    /// <param name="hashes">Receives the hash of each code.</param>
    /// <returns>The secret that holds the codes, one per line.</returns>
    /// <exception cref="ArgumentException">The length of <paramref name="hashes"/> isn't <see cref="CodeCount"/>.
    /// </exception>
    public static Secret<char> Generate(Span<string> hashes)
    {
        if (hashes.Length != CodeCount)
            throw new ArgumentException(
                "The hashes must hold one entry for each code.",
                nameof(hashes)
            );

        Span<char> issued = stackalloc char[IssuedLength];
        using var issuedLifetime = issued.GetSecureLifetime();
        Span<char> code = stackalloc char[CodeLength];
        using var codeLifetime = code.GetSecureLifetime();

        var alphabet = Alphabet.AsSpan();
        var offset = 0;
        for (var index = 0; index < CodeCount; index++)
        {
            RandomNumberGenerator.GetItems(alphabet, code);

            if (index > 0)
                issued[offset++] = '\n';

            for (var position = 0; position < CodeLength; position++)
            {
                if (position > 0 && position % GroupLength == 0)
                    issued[offset++] = '-';

                issued[offset++] = code[position];
            }

            hashes[index] = Hash(code);
        }

        return Secret.Create<char>(issued);
    }

    /// <summary>
    /// Reads a code as the end user typed it: without spaces and hyphens, in either case, with <c>I</c> and <c>L</c>
    /// read as <c>1</c> and <c>O</c> read as <c>0</c>.
    /// </summary>
    /// <param name="entry">The text the end user typed.</param>
    /// <param name="normalized">Receives the code in its canonical form, when the text is a code.</param>
    /// <returns><see langword="true"/> when exactly the characters of a code remain.</returns>
    /// <exception cref="ArgumentException">The length of <paramref name="normalized"/> isn't <see cref="CodeLength"/>.
    /// </exception>
    public static bool TryNormalize(ReadOnlySpan<char> entry, Span<char> normalized)
    {
        if (normalized.Length != CodeLength)
            throw new ArgumentException(
                "The buffer must hold exactly one code.",
                nameof(normalized)
            );

        var count = 0;
        foreach (var character in entry)
        {
            if (character is ' ' or '-')
                continue;

            var upper = char.ToUpperInvariant(character);
            upper = upper switch
            {
                'I' or 'L' => '1',
                'O' => '0',
                _ => upper,
            };

            if (count == CodeLength || !Alphabet.Contains(upper))
                return false;

            normalized[count++] = upper;
        }

        return count == CodeLength;
    }

    /// <summary>
    /// Hashes a code.
    /// </summary>
    /// <param name="normalized">The code in its canonical form.</param>
    /// <returns>The base64url encoding of the SHA-256 digest of the code.</returns>
    public static string Hash(ReadOnlySpan<char> normalized)
    {
        Span<byte> bytes = stackalloc byte[CodeLength];
        using var bytesLifetime = bytes.GetSecureLifetime();
        SecureEncoding.ASCII.GetBytes(normalized, bytes);

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, digest);
        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
    }

    /// <summary>
    /// Finds the hash of a code among the hashes of a set. Every hash is compared, and each in constant time.
    /// </summary>
    /// <param name="hashes">The hashes of the codes that are unused.</param>
    /// <param name="entry">The text the end user typed.</param>
    /// <returns>The index of the matching hash, or -1 when none matches or the entry isn't a code.</returns>
    public static int IndexOf(IReadOnlyList<string> hashes, ReadOnlySpan<char> entry)
    {
        Span<char> normalized = stackalloc char[CodeLength];
        using var normalizedLifetime = normalized.GetSecureLifetime();
        if (!TryNormalize(entry, normalized))
            return -1;

        var presentedHash = Hash(normalized);
        var presented = SecureEncoding.ASCII.GetBytes(presentedHash);
        var found = -1;
        for (var index = 0; index < hashes.Count; index++)
        {
            var candidate = SecureEncoding.ASCII.GetBytes(hashes[index]);
            if (CryptographicOperations.FixedTimeEquals(presented, candidate) && found < 0)
                found = index;
        }

        return found;
    }
}
