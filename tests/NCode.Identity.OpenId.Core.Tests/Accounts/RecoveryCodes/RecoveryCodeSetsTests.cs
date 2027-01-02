// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.RecoveryCodes;

public sealed class RecoveryCodeSetsTests
{
    [Fact]
    public void Generate_Always_ReturnsTenDistinctCodesInTheGroupedShape()
    {
        var codes = RecoveryCodeSets.Generate();

        Assert.Equal(RecoveryCodeSets.CodeCount, codes.Length);
        Assert.Equal(codes.Length, codes.Distinct().Count());
        foreach (var code in codes)
        {
            Assert.Matches(new Regex("^[0-9A-HJKMNP-TV-Z]{5}(-[0-9A-HJKMNP-TV-Z]{5}){4}$"), code);
            Assert.All(
                code.Replace("-", string.Empty),
                character => Assert.Contains(character, RecoveryCodeSets.Alphabet)
            );
        }
    }

    [Fact]
    public void TryNormalize_SpacesHyphensAndLowerCase_ReturnsCanonicalCode()
    {
        var result = RecoveryCodeSets.TryNormalize(
            "7k2qd 0xwab-m4t9r hzc31 vpe6n",
            out var normalized
        );

        Assert.True(result);
        Assert.Equal("7K2QD0XWABM4T9RHZC31VPE6N", normalized);
    }

    [Theory]
    [InlineData("I7K2QD0XWABM4T9RHZC31VPE6", "17K2QD0XWABM4T9RHZC31VPE6")]
    [InlineData("L7K2QD0XWABM4T9RHZC31VPE6", "17K2QD0XWABM4T9RHZC31VPE6")]
    [InlineData("O7K2QD0XWABM4T9RHZC31VPE6", "07K2QD0XWABM4T9RHZC31VPE6")]
    public void TryNormalize_ConfusableLetter_ReadsItAsADigit(string entry, string expected)
    {
        var result = RecoveryCodeSets.TryNormalize(entry, out var normalized);

        Assert.True(result);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("7K2QD0XWABM4T9RHZC31VPE6U")]
    [InlineData("7K2QD0XWABM4T9RHZC31VPE6")]
    [InlineData("7K2QD0XWABM4T9RHZC31VPE6NN")]
    public void TryNormalize_NotACode_ReturnsFalse(string entry)
    {
        var result = RecoveryCodeSets.TryNormalize(entry, out var normalized);

        Assert.False(result);
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void IndexOf_HashOfTheSecondCode_ReturnsOne()
    {
        var hashes = new[]
        {
            RecoveryCodeSets.Hash("7K2QD0XWABM4T9RHZC31VPE6N"),
            RecoveryCodeSets.Hash("AAAAABBBBBCCCCCDDDDDEEEEE"),
            RecoveryCodeSets.Hash("00000111112222233333VVVVV"),
        };

        var index = RecoveryCodeSets.IndexOf(hashes, "AAAAABBBBBCCCCCDDDDDEEEEE");

        Assert.Equal(1, index);
    }

    [Fact]
    public void IndexOf_AnotherCode_ReturnsMinusOne()
    {
        var hashes = new[]
        {
            RecoveryCodeSets.Hash("7K2QD0XWABM4T9RHZC31VPE6N"),
            RecoveryCodeSets.Hash("AAAAABBBBBCCCCCDDDDDEEEEE"),
        };

        var index = RecoveryCodeSets.IndexOf(hashes, "00000111112222233333VVVVV");

        Assert.Equal(-1, index);
    }
}
