// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.Interactive;

namespace NCode.Identity.OpenId.Accounts.Authentication.Totp;

/// <summary>
/// Builds what an end user sets an authenticator app up with: the secret as Base32 text and the <c>otpauth</c> URI that
/// a QR code carries.
/// </summary>
// See ADR-1567.
internal static class TotpSetups
{
    /// <summary>
    /// The number of characters the setup key is shown in groups of.
    /// </summary>
    private const int GroupLength = 4;

    /// <summary>
    /// Creates the setup of a secret. Both texts are written into pinned buffers that are cleared when they are
    /// released, so neither ever is a string.
    /// </summary>
    /// <param name="secret">The secret of the authenticator.</param>
    /// <param name="issuer">The name that the app shows the code under, such as the tenant's.</param>
    /// <param name="account">The name of the account, such as its user name.</param>
    /// <returns>The <see cref="InteractiveSecondFactorSetup"/>, which the caller disposes.</returns>
    public static InteractiveSecondFactorSetup Create(
        ReadOnlySpan<byte> secret,
        string issuer,
        string account
    )
    {
        using var textOwner = BinaryTextEncoding.RentEncoded(
            secret,
            BinaryTextFormat.Base32,
            isSensitive: true,
            out Span<char> text
        );

        var separatorCount = (text.Length - 1) / GroupLength;
        using var keyOwner = BufferFactory.Rent<char>(
            text.Length + separatorCount,
            isSensitive: true,
            out Span<char> key
        );
        WriteGroups(text, key);

        var escapedIssuer = Escape(issuer);
        var escapedAccount = Escape(account);
        var prefix = $"otpauth://totp/{escapedIssuer}:{escapedAccount}?secret=";

        // An authenticator app reads the URI, so its numbers are formatted with the invariant culture, as every value
        // meant for a machine is.
        var suffix = string.Create(
            CultureInfo.InvariantCulture,
            $"&issuer={escapedIssuer}&algorithm={TotpAlgorithms.Sha1}&digits={TotpCredentialData.EnrolledDigits}&period={TotpCredentialData.EnrolledPeriod}"
        );
        using var uriOwner = BufferFactory.Rent<char>(
            prefix.Length + text.Length + suffix.Length,
            isSensitive: true,
            out Span<char> uri
        );
        prefix.CopyTo(uri);
        text.CopyTo(uri[prefix.Length..]);
        suffix.CopyTo(uri[(prefix.Length + text.Length)..]);

        var setupKey = Secret.Create<char>(key);
        var setupUri = Secret.Create<char>(uri);
        return new InteractiveSecondFactorSetup(setupKey, setupUri);
    }

    /// <summary>
    /// Writes a text in groups with a space between them.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="destination">The buffer that receives the groups.</param>
    private static void WriteGroups(ReadOnlySpan<char> text, Span<char> destination)
    {
        var written = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (index > 0 && index % GroupLength == 0)
                destination[written++] = ' ';

            destination[written++] = text[index];
        }
    }

    /// <summary>
    /// Percent-encodes a part of the URI's label. A colon separates the issuer from the account, so a colon inside
    /// either is written as a space.
    /// </summary>
    /// <param name="value">The issuer or the account.</param>
    /// <returns>The percent-encoded value.</returns>
    private static string Escape(string value)
    {
        var withoutColons = value.Replace(':', ' ');
        return Uri.EscapeDataString(withoutColons);
    }
}
