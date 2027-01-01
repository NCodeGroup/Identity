// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Authentication.Totp;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Totp;

public sealed class TotpSetupsTests
{
    private const string Base32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private static byte[] Secret { get; } = SecureEncoding.ASCII.GetBytes("12345678901234567890");

    #region Create Tests

    [Fact]
    public void Create_Always_ShowsTheKeyInGroupsOfFour()
    {
        using var setup = TotpSetups.Create(Secret, "Acme", "user");

        Assert.Equal("GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ", setup.SetupKey.Reveal().ToString());
    }

    [Theory]
    [InlineData("Acme", "user", "Acme", "user")]
    [InlineData("Acme: EU", "a:b", "Acme%20%20EU", "a%20b")]
    [InlineData("Société", "user@example.com", "Soci%C3%A9t%C3%A9", "user%40example.com")]
    public void Create_Always_EscapesTheLabelOfTheUri(
        string issuer,
        string account,
        string expectedIssuer,
        string expectedAccount
    )
    {
        using var setup = TotpSetups.Create(Secret, issuer, account);

        Assert.Equal(
            $"otpauth://totp/{expectedIssuer}:{expectedAccount}?secret={Base32}"
                + $"&issuer={expectedIssuer}&algorithm=SHA1&digits=6&period=30",
            setup.SetupUri.Reveal().ToString()
        );
    }

    #endregion
}
