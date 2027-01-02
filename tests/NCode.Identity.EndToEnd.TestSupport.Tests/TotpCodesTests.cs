// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.EndToEnd.TestSupport.Tests;

public class TotpCodesTests
{
    // The Base32 form of the ASCII key "12345678901234567890" of RFC 6238's SHA-1 vectors.
    private const string SetupKey = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    public void Compute_WithRfc6238Vector_ReturnsTheExpectedCode(long seconds, string expected)
    {
        var actual = TotpCodes.Compute(SetupKey, DateTimeOffset.FromUnixTimeSeconds(seconds));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Compute_WithSpacesInTheKey_ReturnsTheSameCode()
    {
        var spaced = "GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ";

        var actual = TotpCodes.Compute(spaced, DateTimeOffset.FromUnixTimeSeconds(59));

        Assert.Equal("287082", actual);
    }
}
