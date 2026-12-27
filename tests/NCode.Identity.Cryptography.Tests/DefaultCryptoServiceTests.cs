// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using NCode.Buffers;

namespace NCode.Identity.Cryptography;

public class DefaultCryptoServiceTests
{
    private DefaultCryptoService Service { get; } = new();

    #region GenerateBytes Tests

    [Fact]
    public void GenerateBytes_FillsDestination()
    {
        var destination = new byte[32];

        Service.GenerateBytes(destination);

        // Extremely unlikely to be all zeros after a cryptographic fill.
        Assert.NotEqual(-1, destination.AsSpan().IndexOfAnyExcept((byte)0));
    }

    #endregion

    #region GenerateKey Tests

    [Theory]
    [InlineData(16)]
    [InlineData(64)]
    [InlineData(128)]
    public void GenerateKey_ReturnsEncodedKeyOfExpectedLength(int byteLength)
    {
        var result = Service.GenerateKey(byteLength, BinaryTextFormat.HexUpper);

        Assert.Equal(byteLength * 2, result.Length);
    }

    [Fact]
    public void GenerateKey_ProducesDifferentKeys()
    {
        var first = Service.GenerateKey(32, BinaryTextFormat.Base64UrlStrict);
        var second = Service.GenerateKey(32, BinaryTextFormat.Base64UrlStrict);

        Assert.NotEqual(first, second);
    }

    #endregion

    #region GenerateUrlSafeSecret Tests

    [Theory]
    [InlineData(16, 22)]
    [InlineData(32, 43)]
    [InlineData(64, 86)]
    public void GenerateUrlSafeSecret_ReturnsBase64UrlTextOfTheKeyLength(
        int byteLength,
        int textLength
    )
    {
        using var secret = Service.GenerateUrlSafeSecret(byteLength);

        var revealed = secret.Reveal().ToString();

        Assert.Equal(textLength, revealed.Length);
        Assert.DoesNotContain('+', revealed);
        Assert.DoesNotContain('/', revealed);
        Assert.DoesNotContain('=', revealed);
    }

    [Fact]
    public void GenerateUrlSafeSecret_ProducesDifferentSecrets()
    {
        using var first = Service.GenerateUrlSafeSecret(32);
        using var second = Service.GenerateUrlSafeSecret(32);

        var firstText = first.Reveal().ToString();
        var secondText = second.Reveal().ToString();

        Assert.NotEqual(firstText, secondText);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GenerateUrlSafeSecret_WhenTheLengthIsNotPositive_Throws(int byteLength)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            Service.GenerateUrlSafeSecret(byteLength)
        );

        Assert.Equal("byteLength", exception.ParamName);
    }

    #endregion

    #region HashValue (bytes) Tests

    [Theory]
    [InlineData("SHA1")]
    [InlineData("SHA256")]
    [InlineData("SHA384")]
    [InlineData("SHA512")]
    public void HashValue_Bytes_MatchesFrameworkHash(string hashAlgorithm)
    {
        byte[] data = "hello world"u8.ToArray();

        var result = Service.HashValue(
            data,
            new HashAlgorithmName(hashAlgorithm),
            BinaryTextFormat.HexUpper
        );

        byte[] expected = hashAlgorithm switch
        {
            // SHA-1 is a supported algorithm of the service under test, so the oracle must name it too.
#pragma warning disable CA5350
            "SHA1" => SHA1.HashData(data),
#pragma warning restore CA5350
            "SHA256" => SHA256.HashData(data),
            "SHA384" => SHA384.HashData(data),
            _ => SHA512.HashData(data),
        };
        Assert.Equal(
            BinaryTextEncoding.EncodeToString(expected, BinaryTextFormat.HexUpper),
            result
        );
    }

    [Fact]
    public void HashValue_Bytes_WhenUnsupportedAlgorithm_Throws()
    {
        byte[] data = [1, 2, 3];

        Assert.ThrowsAny<CryptographicException>(() =>
            Service.HashValue(data, new HashAlgorithmName("unknown"), BinaryTextFormat.HexUpper)
        );
    }

    [Theory]
    [InlineData(BinaryTextFormat.Base64)]
    [InlineData(BinaryTextFormat.Base64UrlStrict)]
    [InlineData(BinaryTextFormat.HexUpper)]
    public void HashValue_Bytes_WritesTheHashInTheFormat(BinaryTextFormat format)
    {
        byte[] data = [0xFB, 0xFF, 0xFE];

        var result = Service.HashValue(data, HashAlgorithmName.SHA256, format);

        var expected = BinaryTextEncoding.EncodeToString(SHA256.HashData(data), format);
        Assert.Equal(expected, result);
    }

    #endregion

    #region HashValue (string) Tests

    [Fact]
    public void HashValue_String_WithDefaultEncoding_MatchesUtf8()
    {
        const string data = "hello world";

        var result = Service.HashValue(data, HashAlgorithmName.SHA256, BinaryTextFormat.HexUpper);

        var expected = BinaryTextEncoding.EncodeToString(
            SHA256.HashData(SecureEncoding.UTF8.GetBytes(data)),
            BinaryTextFormat.HexUpper
        );
        Assert.Equal(expected, result);
    }

    [Fact]
    public void HashValue_String_WithLargeInput_MatchesUtf8()
    {
        var data = new string('x', 500);

        var result = Service.HashValue(data, HashAlgorithmName.SHA256, BinaryTextFormat.HexUpper);

        var expected = BinaryTextEncoding.EncodeToString(
            SHA256.HashData(SecureEncoding.UTF8.GetBytes(data)),
            BinaryTextFormat.HexUpper
        );
        Assert.Equal(expected, result);
    }

    [Fact]
    public void HashValue_String_WithCustomEncoding_UsesEncoding()
    {
        const string data = "hello";
        var utf16 = new UnicodeEncoding(
            bigEndian: false,
            byteOrderMark: false,
            throwOnInvalidBytes: true
        );

        var result = Service.HashValue(
            data,
            HashAlgorithmName.SHA256,
            BinaryTextFormat.HexUpper,
            utf16
        );

        var expected = BinaryTextEncoding.EncodeToString(
            SHA256.HashData(utf16.GetBytes(data)),
            BinaryTextFormat.HexUpper
        );
        Assert.Equal(expected, result);
    }

    #endregion
}
