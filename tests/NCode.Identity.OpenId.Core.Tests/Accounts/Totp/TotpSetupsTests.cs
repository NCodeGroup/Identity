// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.Authentication.Totp;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Totp;

public sealed class TotpSetupsTests
{
    private const string Base32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private static byte[] Secret { get; } = "12345678901234567890"u8.ToArray();

    #region Create Tests

    [Fact]
    public void Create_Always_ShowsTheKeyInGroupsOfFour()
    {
        using var setup = TotpSetups.Create(Secret, "Acme", "user");

        var setupKey = setup.SetupKey;
        Assert.NotNull(setupKey);
        Assert.Equal("GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ", setupKey.Reveal().ToString());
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

        var setupUri = setup.SetupUri;
        Assert.NotNull(setupUri);
        Assert.Equal(
            $"otpauth://totp/{expectedIssuer}:{expectedAccount}?secret={Base32}"
                + $"&issuer={expectedIssuer}&algorithm=SHA1&digits=6&period=30",
            setupUri.Reveal().ToString()
        );
    }

    #endregion
}
