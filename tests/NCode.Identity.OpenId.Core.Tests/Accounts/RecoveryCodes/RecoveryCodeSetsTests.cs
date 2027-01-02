// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.RecoveryCodes;

public sealed class RecoveryCodeSetsTests
{
    private static string[] GenerateCodes(Span<string> hashes)
    {
        using var issued = RecoveryCodeSets.Generate(hashes);
        return issued.Reveal().ToString().Split('\n');
    }

    private static string Normalize(string entry)
    {
        Span<char> normalized = stackalloc char[RecoveryCodeSets.CodeLength];
        return RecoveryCodeSets.TryNormalize(entry, normalized)
            ? normalized.ToString()
            : string.Empty;
    }

    private static string HashOf(string code) => RecoveryCodeSets.Hash(code);

    [Fact]
    public void Generate_Always_ReturnsTenDistinctCodesInTheGroupedShape()
    {
        var codes = GenerateCodes(new string[RecoveryCodeSets.CodeCount]);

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
    public void Generate_Always_HashesEachIssuedCode()
    {
        var hashes = new string[RecoveryCodeSets.CodeCount];

        var codes = GenerateCodes(hashes);

        Assert.Equal(RecoveryCodeSets.CodeCount, codes.Length);
        for (var index = 0; index < codes.Length; index++)
        {
            Assert.Equal(HashOf(codes[index].Replace("-", string.Empty)), hashes[index]);
        }
    }

    [Fact]
    public void Generate_WrongNumberOfHashes_Throws()
    {
        Assert.Throws<ArgumentException>(() => RecoveryCodeSets.Generate(new string[1]));
    }

    [Fact]
    public void TryNormalize_SpacesHyphensAndLowerCase_ReturnsCanonicalCode()
    {
        var normalized = Normalize("7k2qd 0xwab-m4t9r hzc31 vpe6n");

        Assert.Equal("7K2QD0XWABM4T9RHZC31VPE6N", normalized);
    }

    [Theory]
    [InlineData("I7K2QD0XWABM4T9RHZC31VPE6", "17K2QD0XWABM4T9RHZC31VPE6")]
    [InlineData("L7K2QD0XWABM4T9RHZC31VPE6", "17K2QD0XWABM4T9RHZC31VPE6")]
    [InlineData("O7K2QD0XWABM4T9RHZC31VPE6", "07K2QD0XWABM4T9RHZC31VPE6")]
    public void TryNormalize_ConfusableLetter_ReadsItAsADigit(string entry, string expected)
    {
        var normalized = Normalize(entry);

        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("7K2QD0XWABM4T9RHZC31VPE6U")]
    [InlineData("7K2QD0XWABM4T9RHZC31VPE6")]
    [InlineData("7K2QD0XWABM4T9RHZC31VPE6NN")]
    public void TryNormalize_NotACode_ReturnsFalse(string entry)
    {
        var result = RecoveryCodeSets.TryNormalize(entry, new char[RecoveryCodeSets.CodeLength]);

        Assert.False(result);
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

    [Fact]
    public void IndexOf_EntryThatIsNotACode_ReturnsMinusOne()
    {
        var hashes = new[] { HashOf("7K2QD0XWABM4T9RHZC31VPE6N") };

        var index = RecoveryCodeSets.IndexOf(hashes, "not a code");

        Assert.Equal(-1, index);
    }
}
