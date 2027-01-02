// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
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
    /// Generates a set of codes, each as five groups of five characters joined by hyphens.
    /// </summary>
    /// <returns>The codes.</returns>
    public static string[] Generate()
    {
        var codes = new string[CodeCount];
        for (var index = 0; index < codes.Length; index++)
        {
            var characters = RandomNumberGenerator.GetItems<char>(Alphabet, CodeLength);
            var builder = new StringBuilder(CodeLength + (CodeLength / GroupLength) - 1);
            for (var position = 0; position < characters.Length; position++)
            {
                if (position > 0 && position % GroupLength == 0)
                    builder.Append('-');

                builder.Append(characters[position]);
            }

            codes[index] = builder.ToString();
        }

        return codes;
    }

    /// <summary>
    /// Reads a code as the end user typed it: without spaces and hyphens, in either case, with <c>I</c> and <c>L</c>
    /// read as <c>1</c> and <c>O</c> read as <c>0</c>.
    /// </summary>
    /// <param name="entry">The text the end user typed.</param>
    /// <param name="normalized">The code in its canonical form, when the text is a code.</param>
    /// <returns><see langword="true"/> when exactly the characters of a code remain.</returns>
    public static bool TryNormalize(ReadOnlySpan<char> entry, out string normalized)
    {
        normalized = string.Empty;
        Span<char> buffer = stackalloc char[CodeLength];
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

            buffer[count++] = upper;
        }

        if (count != CodeLength)
            return false;

        normalized = new string(buffer);
        return true;
    }

    /// <summary>
    /// Hashes a code.
    /// </summary>
    /// <param name="normalized">The code in its canonical form.</param>
    /// <returns>The base64url encoding of the SHA-256 digest of the code.</returns>
    public static string Hash(string normalized)
    {
        var bytes = SecureEncoding.ASCII.GetBytes(normalized);
        var digest = SHA256.HashData(bytes);
        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
    }

    /// <summary>
    /// Finds the hash of a code among the hashes of a set. Every hash is compared, and each in constant time.
    /// </summary>
    /// <param name="hashes">The hashes of the codes that are unused.</param>
    /// <param name="normalized">The code in its canonical form.</param>
    /// <returns>The index of the matching hash, or -1 when none matches.</returns>
    public static int IndexOf(IReadOnlyList<string> hashes, string normalized)
    {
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
