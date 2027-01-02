// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Formats.Cbor;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using NCode.Cose;
using NCode.Cose.Keys;
using NCode.Identity.WebAuthn.Algorithms;
using NCode.Jose;
using NCode.Secrets;
using Xunit;

namespace NCode.Identity.WebAuthn.Tests;

public class WebAuthnAlgorithmTests
{
    private static byte[] Data { get; } = [1, 2, 3, 4, 5, 6, 7, 8];

    private static ICoseKeyConverter CreateConverter()
    {
        var services = new ServiceCollection();
        services.AddSecretsLibrary().AddJoseLibrary().AddCoseLibrary();
        return services.BuildServiceProvider().GetRequiredService<ICoseKeyConverter>();
    }

    private static IWebAuthnSignatureAlgorithm GetAlgorithm(int identifier) =>
        WebAuthnAlgorithms.CreateDefaults().Single(algorithm => algorithm.Identifier == identifier);

    private static byte[] CreateEcCoseKey(ECDsa key, int algorithm, int curve)
    {
        var parameters = key.ExportParameters(includePrivateParameters: false);
        var writer = new CborWriter(CborConformanceMode.Ctap2Canonical);
        writer.WriteStartMap(5);
        writer.WriteInt32(1);
        writer.WriteInt32(2);
        writer.WriteInt32(3);
        writer.WriteInt32(algorithm);
        writer.WriteInt32(-1);
        writer.WriteInt32(curve);
        writer.WriteInt32(-2);
        writer.WriteByteString(parameters.Q.X!);
        writer.WriteInt32(-3);
        writer.WriteByteString(parameters.Q.Y!);
        writer.WriteEndMap();
        return writer.Encode();
    }

    private static byte[] CreateRsaCoseKey(RSA key)
    {
        var parameters = key.ExportParameters(includePrivateParameters: false);
        var writer = new CborWriter(CborConformanceMode.Ctap2Canonical);
        writer.WriteStartMap(3);
        writer.WriteInt32(1);
        writer.WriteInt32(3);
        writer.WriteInt32(-1);
        writer.WriteByteString(parameters.Modulus!);
        writer.WriteInt32(-2);
        writer.WriteByteString(parameters.Exponent!);
        writer.WriteEndMap();
        return writer.Encode();
    }

    [Theory]
    [InlineData(WebAuthnAlgorithms.Es256, 1, "nistP256", "SHA256")]
    [InlineData(WebAuthnAlgorithms.Es384, 2, "nistP384", "SHA384")]
    [InlineData(WebAuthnAlgorithms.Es512, 3, "nistP521", "SHA512")]
    public void Verify_WithAnEcdsaSignature_VerifiesARightSignatureAndFailsAChangedOne(
        int identifier,
        int curve,
        string curveName,
        string hashName
    )
    {
        using var ecdsa = ECDsa.Create(ECCurve.CreateFromFriendlyName(curveName));
        var hash = new HashAlgorithmName(hashName);
        var signature = ecdsa.SignData(Data, hash, DSASignatureFormat.Rfc3279DerSequence);
        var publicKey = CreateConverter().ReadPublicKey(CreateEcCoseKey(ecdsa, identifier, curve));
        var algorithm = GetAlgorithm(identifier);
        var changed = Data.ToArray();
        changed[0] ^= 1;

        Assert.True(algorithm.IsKeyCompatible(publicKey));
        Assert.True(algorithm.Verify(publicKey, Data, signature));
        Assert.False(algorithm.Verify(publicKey, changed, signature));
    }

    [Fact]
    public void Verify_WithAChangedSignatureByte_ReturnsFalse()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signature = ecdsa.SignData(
            Data,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence
        );
        var publicKey = CreateConverter()
            .ReadPublicKey(CreateEcCoseKey(ecdsa, WebAuthnAlgorithms.Es256, 1));
        signature[^1] ^= 1;

        Assert.False(GetAlgorithm(WebAuthnAlgorithms.Es256).Verify(publicKey, Data, signature));
    }

    [Fact]
    public void Verify_WithAMalformedDer_ReturnsFalse()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = CreateConverter()
            .ReadPublicKey(CreateEcCoseKey(ecdsa, WebAuthnAlgorithms.Es256, 1));
        var algorithm = GetAlgorithm(WebAuthnAlgorithms.Es256);

        Assert.False(algorithm.Verify(publicKey, Data, [0x30, 0x02, 0x02]));
        Assert.False(algorithm.Verify(publicKey, Data, []));
    }

    [Fact]
    public void Verify_WithAnIntegerLongerThanTheField_ReturnsFalse()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = CreateConverter()
            .ReadPublicKey(CreateEcCoseKey(ecdsa, WebAuthnAlgorithms.Es256, 1));
        var oversized = new byte[34];
        oversized.AsSpan().Fill(0x7f);
        var signature = new byte[] { 0x30, 0x26, 0x02, 0x22 }
            .Concat(oversized)
            .Concat(new byte[] { 0x02, 0x01, 0x01 })
            .ToArray();

        Assert.False(GetAlgorithm(WebAuthnAlgorithms.Es256).Verify(publicKey, Data, signature));
    }

    [Fact]
    public void IsKeyCompatible_WithAP384KeyForEs256_ReturnsFalse()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var publicKey = CreateConverter()
            .ReadPublicKey(CreateEcCoseKey(ecdsa, WebAuthnAlgorithms.Es384, 2));

        Assert.False(GetAlgorithm(WebAuthnAlgorithms.Es256).IsKeyCompatible(publicKey));
        Assert.False(GetAlgorithm(WebAuthnAlgorithms.Es256).Verify(publicKey, Data, new byte[8]));
        Assert.True(GetAlgorithm(WebAuthnAlgorithms.Es384).IsKeyCompatible(publicKey));
    }

    [Fact]
    public void Verify_WithAnRsaSignature_VerifiesARightSignatureAndFailsAChangedOne()
    {
        using var rsa = RSA.Create(2048);
        var signature = rsa.SignData(Data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var publicKey = CreateConverter().ReadPublicKey(CreateRsaCoseKey(rsa));
        var algorithm = GetAlgorithm(WebAuthnAlgorithms.Rs256);
        var changed = Data.ToArray();
        changed[0] ^= 1;

        Assert.True(algorithm.IsKeyCompatible(publicKey));
        Assert.True(algorithm.Verify(publicKey, Data, signature));
        Assert.False(algorithm.Verify(publicKey, changed, signature));
    }

    [Fact]
    public void IsKeyCompatible_WithA1024BitRsaKey_ReturnsFalse()
    {
        using var rsa = RSA.Create(1024);
        var publicKey = CreateConverter().ReadPublicKey(CreateRsaCoseKey(rsa));

        Assert.False(GetAlgorithm(WebAuthnAlgorithms.Rs256).IsKeyCompatible(publicKey));
    }

    [Fact]
    public void CreateDefaults_Always_ReturnsTheFourAlgorithmsInOrder()
    {
        var identifiers = WebAuthnAlgorithms
            .CreateDefaults()
            .Select(algorithm => algorithm.Identifier);

        Assert.Equal([-7, -35, -36, -257], identifiers);
    }
}
