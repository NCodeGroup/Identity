// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using NCode.Buffers;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// Computes the codes of an authenticator app and reads the setup key of the enrollment page, so a test can enroll and
/// answer a time-based one-time password the way a person's app does.
/// </summary>
public static partial class TotpTestCodes
{
    /// <summary>
    /// Computes the code of RFC 6238 from the setup key the enrollment page shows, as an authenticator app does.
    /// </summary>
    /// <param name="clock">The clock whose time the code is computed for.</param>
    /// <param name="setupKey">The Base32 setup key, with or without the spaces the page groups it by.</param>
    /// <param name="stepOffset">The number of 30-second steps from the clock's current step.</param>
    /// <returns>The six-digit code.</returns>
    [SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "RFC 6238 computes a code with HMAC-SHA-1, which every authenticator app supports."
    )]
    public static string Compute(TimeProvider clock, string setupKey, int stepOffset = 0)
    {
        var base32 = setupKey.Replace(" ", string.Empty, StringComparison.Ordinal);
        var secret = BinaryTextEncoding.DecodeToArray(base32, BinaryTextFormat.Base32);
        var step = clock.GetUtcNow().ToUnixTimeSeconds() / 30 + stepOffset;
        var counter = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(counter);

        var hash = HMACSHA1.HashData(secret, counter);
        var offset = hash[^1] & 0x0F;
        var number =
            (hash[offset] & 0x7F) << 24
            | hash[offset + 1] << 16
            | hash[offset + 2] << 8
            | hash[offset + 3];
        return (number % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Reads the setup key of the <c>&lt;code id="setup-key"&gt;</c> element of an enrollment page and asserts that the
    /// page shows one.
    /// </summary>
    /// <param name="page">The HTML of the enrollment setup page.</param>
    /// <returns>The setup key, as the page shows it.</returns>
    public static string ReadSetupKey(string page)
    {
        var match = SetupKeyRegex().Match(page);
        Assert.True(match.Success, page);
        return match.Groups[1].Value;
    }

    [GeneratedRegex("<code id=\"setup-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex SetupKeyRegex();
}
