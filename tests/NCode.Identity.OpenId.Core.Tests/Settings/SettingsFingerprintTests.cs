// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using NCode.Buffers;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Settings;

public class SettingsFingerprintTests
{
    private static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);

    private static SettingDescriptor<bool> FlagDescriptor { get; } =
        new() { Name = "flag", AppliesTo = ["platform"] };

    private static SettingDescriptor<List<string>> ListDescriptor { get; } =
        new() { Name = "list", AppliesTo = ["platform"] };

    private static Setting<bool> CreateFlag(bool value) => new(FlagDescriptor, value);

    private static Setting<List<string>> CreateList(params string[] values) =>
        new(ListDescriptor, [.. values]);

    #region Compute Tests

    [Fact]
    public void Compute_WhenTheSettingsAreInAnotherOrder_ReturnsTheSameFingerprint()
    {
        var first = SettingsFingerprint.Compute(
            [CreateFlag(true), CreateList("a", "b")],
            JsonOptions
        );

        var second = SettingsFingerprint.Compute(
            [CreateList("a", "b"), CreateFlag(true)],
            JsonOptions
        );

        Assert.Equal(first, second);
    }

    [Fact]
    public void Compute_WhenAListIsInAnotherOrder_ReturnsTheSameFingerprint()
    {
        var first = SettingsFingerprint.Compute([CreateList("a", "b", "c")], JsonOptions);

        var second = SettingsFingerprint.Compute([CreateList("c", "a", "b")], JsonOptions);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Compute_WhenAValueChanges_ReturnsAnotherFingerprint()
    {
        var first = SettingsFingerprint.Compute([CreateFlag(true)], JsonOptions);

        var second = SettingsFingerprint.Compute([CreateFlag(false)], JsonOptions);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Compute_WhenASettingIsAdded_ReturnsAnotherFingerprint()
    {
        var first = SettingsFingerprint.Compute([CreateFlag(true)], JsonOptions);

        var second = SettingsFingerprint.Compute([CreateFlag(true), CreateList("a")], JsonOptions);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Compute_ReturnsABase64UrlSha256()
    {
        var fingerprint = SettingsFingerprint.Compute([CreateFlag(true)], JsonOptions);

        Assert.Equal(43, fingerprint.Length);
        Assert.DoesNotContain('=', fingerprint);
        Assert.DoesNotContain('+', fingerprint);
        Assert.DoesNotContain('/', fingerprint);
    }

    [Fact]
    public void Compute_WhenTheSettingsAreUnordered_HashesTheLengthPrefixedNamesAndValues()
    {
        var fingerprint = SettingsFingerprint.Compute(
            [CreateList("b", "a"), CreateFlag(true)],
            JsonOptions
        );

        byte[] layout =
        [
            0,
            0,
            0,
            4,
            .. "flag"u8,
            0,
            0,
            0,
            4,
            .. "true"u8,
            0,
            0,
            0,
            4,
            .. "list"u8,
            0,
            0,
            0,
            9,
            .. """["a","b"]"""u8,
        ];
        var expected = BinaryTextEncoding.EncodeToString(
            SHA256.HashData(layout),
            BinaryTextFormat.Base64UrlStrict
        );
        Assert.Equal(expected, fingerprint);
    }

    #endregion
}
