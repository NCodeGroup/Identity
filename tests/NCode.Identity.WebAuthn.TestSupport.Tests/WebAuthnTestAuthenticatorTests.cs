// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NCode.Buffers;
using Xunit;

namespace NCode.Identity.WebAuthn.TestSupport.Tests;

public sealed class WebAuthnTestAuthenticatorTests
{
    private const string RelyingPartyId = "example.org";

    private const string Origin = "https://example.org";

    private static string Challenge { get; } =
        BinaryTextEncoding.EncodeToString(
            SHA256.HashData("challenge"u8),
            BinaryTextFormat.Base64UrlStrict
        );

    [Fact]
    public void CreateRegistrationResponse_AuthenticatorData_StartsWithTheRelyingPartyIdHashAndCarriesTheCredential()
    {
        using var authenticator = new WebAuthnTestAuthenticator();

        var authenticatorData = ReadRegistrationAuthenticatorData(authenticator);

        var relyingPartyIdHash = SHA256.HashData(SecureEncoding.UTF8.GetBytes(RelyingPartyId));
        Assert.Equal(relyingPartyIdHash, authenticatorData[..32]);
        Assert.Equal(0x40, authenticatorData[32] & 0x40);
        Assert.Equal(new byte[] { 0x00, 0x20 }, authenticatorData[53..55]);
        Assert.Equal(authenticator.CredentialId.ToArray(), authenticatorData[55..87]);
    }

    [Fact]
    public void CreateRegistrationResponse_CoseKey_HoldsThePublicPoint()
    {
        using var authenticator = new WebAuthnTestAuthenticator();

        var authenticatorData = ReadRegistrationAuthenticatorData(authenticator);

        var reader = new CborReader(
            authenticatorData.AsMemory(87),
            CborConformanceMode.Ctap2Canonical
        );
        var coseKey = new Dictionary<int, object>();
        var count = reader.ReadStartMap();
        for (var index = 0; index < count; index++)
        {
            var label = reader.ReadInt32();
            coseKey[label] =
                reader.PeekState() == CborReaderState.ByteString
                    ? reader.ReadByteString()
                    : reader.ReadInt32();
        }

        reader.ReadEndMap();
        var publicKey = authenticator.ExportPublicKey();
        Assert.Equal(2, coseKey[1]);
        Assert.Equal(-7, coseKey[3]);
        Assert.Equal(1, coseKey[-1]);
        Assert.Equal(publicKey.Q.X, coseKey[-2]);
        Assert.Equal(publicKey.Q.Y, coseKey[-3]);
    }

    [Fact]
    public void CreateRegistrationResponse_ClientData_EchoesTheChallengeAndTheOrigin()
    {
        using var authenticator = new WebAuthnTestAuthenticator();

        var response = ReadResponse(
            authenticator.CreateRegistrationResponse(CreateRegistrationOptions(), Origin)
        );

        var clientData = JsonElement.Parse(Decode(response, "clientDataJSON"));
        Assert.Equal("webauthn.create", clientData.GetProperty("type").GetString());
        Assert.Equal(Challenge, clientData.GetProperty("challenge").GetString());
        Assert.Equal(Origin, clientData.GetProperty("origin").GetString());
    }

    [Fact]
    public void CreateAuthenticationResponse_Signature_VerifiesOverTheAuthenticatorDataAndTheClientDataHash()
    {
        using var authenticator = new WebAuthnTestAuthenticator();

        var response = ReadResponse(
            authenticator.CreateAuthenticationResponse(CreateAuthenticationOptions(), Origin)
        );

        var authenticatorData = Decode(response, "authenticatorData");
        var clientDataHash = SHA256.HashData(Decode(response, "clientDataJSON"));
        byte[] signedData = [.. authenticatorData, .. clientDataHash];
        using var publicKey = ECDsa.Create(authenticator.ExportPublicKey());
        Assert.True(
            publicKey.VerifyData(
                signedData,
                Decode(response, "signature"),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence
            )
        );
        Assert.Equal(0, authenticatorData[32] & 0x40);
        Assert.Equal(37, authenticatorData.Length);
    }

    [Fact]
    public void CreateAuthenticationResponse_SignCount_IsWrittenBigEndian()
    {
        using var authenticator = new WebAuthnTestAuthenticator { SignCount = 0x01020304 };

        var response = ReadResponse(
            authenticator.CreateAuthenticationResponse(CreateAuthenticationOptions(), Origin)
        );

        var authenticatorData = Decode(response, "authenticatorData");
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0x04 }, authenticatorData[33..37]);
    }

    [Fact]
    public void CreateAuthenticationResponse_UserHandleSet_CarriesTheUserHandle()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            UserHandle = new byte[] { 1, 2, 3 },
        };

        var response = ReadResponse(
            authenticator.CreateAuthenticationResponse(CreateAuthenticationOptions(), Origin)
        );

        Assert.Equal(new byte[] { 1, 2, 3 }, Decode(response, "userHandle"));
    }

    [Fact]
    public void CreateAuthenticationResponse_NoUserHandle_LeavesTheUserHandleOut()
    {
        using var authenticator = new WebAuthnTestAuthenticator();

        var response = ReadResponse(
            authenticator.CreateAuthenticationResponse(CreateAuthenticationOptions(), Origin)
        );

        Assert.False(response.TryGetProperty("userHandle", out _));
    }

    [Fact]
    public void CreateAuthenticationResponse_ClientDataMutator_ReachesTheClientData()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            ClientDataMutator = text =>
                text.Replace("webauthn.get", "webauthn.create", StringComparison.Ordinal),
        };

        var response = ReadResponse(
            authenticator.CreateAuthenticationResponse(CreateAuthenticationOptions(), Origin)
        );

        var clientData = JsonElement.Parse(Decode(response, "clientDataJSON"));
        Assert.Equal("webauthn.create", clientData.GetProperty("type").GetString());
    }

    private static string CreateRegistrationOptions() =>
        new JsonObject
        {
            ["challenge"] = Challenge,
            ["rp"] = new JsonObject { ["id"] = RelyingPartyId, ["name"] = "Example" },
        }.ToJsonString();

    private static string CreateAuthenticationOptions() =>
        new JsonObject { ["challenge"] = Challenge, ["rpId"] = RelyingPartyId }.ToJsonString();

    private static JsonElement ReadResponse(string credentialJson) =>
        JsonElement.Parse(credentialJson).GetProperty("response");

    private static byte[] Decode(JsonElement response, string propertyName) =>
        BinaryTextEncoding.DecodeToArray(
            response.GetProperty(propertyName).GetString(),
            BinaryTextFormat.Base64UrlStrict
        );

    private static byte[] ReadRegistrationAuthenticatorData(WebAuthnTestAuthenticator authenticator)
    {
        var response = ReadResponse(
            authenticator.CreateRegistrationResponse(CreateRegistrationOptions(), Origin)
        );
        var reader = new CborReader(
            Decode(response, "attestationObject"),
            CborConformanceMode.Ctap2Canonical
        );
        var count = reader.ReadStartMap();
        var authenticatorData = Array.Empty<byte>();
        for (var index = 0; index < count; index++)
        {
            if (reader.ReadTextString() == "authData")
            {
                authenticatorData = reader.ReadByteString();
            }
            else
            {
                reader.SkipValue();
            }
        }

        reader.ReadEndMap();
        return authenticatorData;
    }
}
