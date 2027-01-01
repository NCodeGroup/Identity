// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Authentication.Totp;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Totp;

public sealed class TotpCodesTests
{
    private const string Sha1Secret = "12345678901234567890";
    private const string Sha256Secret = "12345678901234567890123456789012";
    private const string Sha512Secret =
        "1234567890123456789012345678901234567890123456789012345678901234";

    private static DateTimeOffset Now { get; } = DateTimeOffset.FromUnixTimeSeconds(1111111109);

    private static byte[] GetSecret(string algorithm) =>
        SecureEncoding.ASCII.GetBytes(
            algorithm switch
            {
                TotpAlgorithms.Sha1 => Sha1Secret,
                TotpAlgorithms.Sha256 => Sha256Secret,
                _ => Sha512Secret,
            }
        );

    private static TotpCredentialData CreateData(long lastAcceptedStep = 0) =>
        TotpCredentialData.CreateEnrolled(lastAcceptedStep);

    private static int ComputeCode(long step) =>
        TotpCodes.Compute(TotpAlgorithms.Sha1, 6, GetSecret(TotpAlgorithms.Sha1), step);

    #region Compute Tests

    // The test vectors of RFC 6238 Appendix B, with the secrets of its errata 2866.
    [Theory]
    [InlineData(59, TotpAlgorithms.Sha1, 94287082)]
    [InlineData(59, TotpAlgorithms.Sha256, 46119246)]
    [InlineData(59, TotpAlgorithms.Sha512, 90693936)]
    [InlineData(1111111109, TotpAlgorithms.Sha1, 07081804)]
    [InlineData(1111111109, TotpAlgorithms.Sha256, 68084774)]
    [InlineData(1111111109, TotpAlgorithms.Sha512, 25091201)]
    [InlineData(1111111111, TotpAlgorithms.Sha1, 14050471)]
    [InlineData(1111111111, TotpAlgorithms.Sha256, 67062674)]
    [InlineData(1111111111, TotpAlgorithms.Sha512, 99943326)]
    [InlineData(1234567890, TotpAlgorithms.Sha1, 89005924)]
    [InlineData(1234567890, TotpAlgorithms.Sha256, 91819424)]
    [InlineData(1234567890, TotpAlgorithms.Sha512, 93441116)]
    [InlineData(2000000000, TotpAlgorithms.Sha1, 69279037)]
    [InlineData(2000000000, TotpAlgorithms.Sha256, 90698825)]
    [InlineData(2000000000, TotpAlgorithms.Sha512, 38618901)]
    [InlineData(20000000000, TotpAlgorithms.Sha1, 65353130)]
    [InlineData(20000000000, TotpAlgorithms.Sha256, 77737706)]
    [InlineData(20000000000, TotpAlgorithms.Sha512, 47863826)]
    public void Compute_Rfc6238Vector_ReturnsItsCode(long unixTime, string algorithm, int expected)
    {
        var step = TotpCodes.GetStep(30, DateTimeOffset.FromUnixTimeSeconds(unixTime));

        var code = TotpCodes.Compute(algorithm, 8, GetSecret(algorithm), step);

        Assert.Equal(expected, code);
    }

    [Fact]
    public void Compute_SixDigits_ReturnsTheLastSixDigitsOfTheVector()
    {
        var code = TotpCodes.Compute(TotpAlgorithms.Sha1, 6, GetSecret(TotpAlgorithms.Sha1), 1);

        Assert.Equal(287082, code);
    }

    [Fact]
    public void Compute_UnknownAlgorithm_Throws()
    {
        Assert.Throws<NotSupportedException>(() => TotpCodes.Compute("MD5", 6, [1], 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void Compute_UnsupportedDigits_Throws(int digits)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TotpCodes.Compute(TotpAlgorithms.Sha1, digits, [1], 1)
        );
    }

    #endregion

    #region TryParse Tests

    [Theory]
    [InlineData("012345", 12345)]
    [InlineData("012 345", 12345)]
    [InlineData(" 987654 ", 987654)]
    public void TryParse_SixDigits_ReturnsTheCode(string text, int expected)
    {
        Assert.True(TotpCodes.TryParse(text, 6, out var code));
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("\u0661\u0662\u0663\u0664\u0665\u0666")]
    public void TryParse_AnythingElse_ReturnsFalse(string text)
    {
        Assert.False(TotpCodes.TryParse(text, 6, out var code));
        Assert.Equal(0, code);
    }

    #endregion

    #region FindStep Tests

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void FindStep_CodeWithinOneStep_ReturnsItsStep(int offset)
    {
        var step = TotpCodes.GetStep(30, Now) + offset;

        var found = TotpCodes.FindStep(
            CreateData(),
            GetSecret(TotpAlgorithms.Sha1),
            ComputeCode(step),
            Now
        );

        Assert.Equal(step, found);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(2)]
    public void FindStep_CodeOutsideTheWindow_ReturnsNull(int offset)
    {
        var step = TotpCodes.GetStep(30, Now) + offset;

        var found = TotpCodes.FindStep(
            CreateData(),
            GetSecret(TotpAlgorithms.Sha1),
            ComputeCode(step),
            Now
        );

        Assert.Null(found);
    }

    [Fact]
    public void FindStep_StepAcceptedBefore_ReturnsNull()
    {
        var step = TotpCodes.GetStep(30, Now);

        var found = TotpCodes.FindStep(
            CreateData(lastAcceptedStep: step),
            GetSecret(TotpAlgorithms.Sha1),
            ComputeCode(step),
            Now
        );

        Assert.Null(found);
    }

    [Fact]
    public void FindStep_StepAfterTheLastAcceptedOne_ReturnsIt()
    {
        var step = TotpCodes.GetStep(30, Now);

        var found = TotpCodes.FindStep(
            CreateData(lastAcceptedStep: step - 1),
            GetSecret(TotpAlgorithms.Sha1),
            ComputeCode(step),
            Now
        );

        Assert.Equal(step, found);
    }

    #endregion
}
