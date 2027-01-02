// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using NCode.Buffers;
using Xunit;

namespace NCode.Identity.WebAuthn.Tests;

public class WebAuthnReaderTests
{
    private static byte[] Decode(string hex) =>
        BinaryTextEncoding.DecodeToArray(hex, BinaryTextFormat.HexLower);

    #region Attestation Object Tests

    [Fact]
    public void TryReadAuthenticatorData_WithTheNoneVector_ReadsTheCredential()
    {
        var vector = WebAuthnTestVectors.NoneEs256;
        var attestationObject = Decode(vector.AttestationObject);

        var readObject = WebAuthnAttestationObject.TryReadAuthenticatorData(
            attestationObject,
            out var authData
        );
        var readData = WebAuthnAuthenticatorData.TryRead(
            authData,
            expectsCredential: true,
            out var data
        );

        Assert.True(readObject);
        Assert.True(readData);
        Assert.True(data.HasCredential);
        Assert.True(data.IsUserPresent);
        Assert.Equal(Decode(vector.CredentialId), data.CredentialId.ToArray());
        Assert.False(data.PublicKey.IsEmpty);
    }

    [Fact]
    public void TryReadAuthenticatorData_WithTheNoneVector_HashesTheRelyingPartyId()
    {
        var vector = WebAuthnTestVectors.NoneEs256;
        var attestationObject = Decode(vector.AttestationObject);
        var expected = SHA256.HashData(
            SecureEncoding.ASCII.GetBytes(WebAuthnTestVectors.RelyingPartyId)
        );

        _ = WebAuthnAttestationObject.TryReadAuthenticatorData(attestationObject, out var authData);
        _ = WebAuthnAuthenticatorData.TryRead(authData, expectsCredential: true, out var data);

        Assert.Equal(expected, data.RpIdHash.ToArray());
    }

    [Fact]
    public void TryReadAuthenticatorData_WithAPackedVector_SkipsTheAttestationStatement()
    {
        var vector = WebAuthnTestVectors.PackedEs384;
        var attestationObject = Decode(vector.AttestationObject);

        var readObject = WebAuthnAttestationObject.TryReadAuthenticatorData(
            attestationObject,
            out var authData
        );
        var readData = WebAuthnAuthenticatorData.TryRead(
            authData,
            expectsCredential: true,
            out var data
        );

        Assert.True(readObject);
        Assert.True(readData);
        Assert.Equal(Decode(vector.CredentialId), data.CredentialId.ToArray());
    }

    [Fact]
    public void TryReadAuthenticatorData_WithTruncatedCbor_ReturnsFalse()
    {
        var attestationObject = Decode(WebAuthnTestVectors.NoneEs256.AttestationObject);

        var read = WebAuthnAttestationObject.TryReadAuthenticatorData(
            attestationObject.AsMemory(0, 40),
            out _
        );

        Assert.False(read);
    }

    #endregion

    #region Authenticator Data Tests

    [Fact]
    public void TryRead_WithTheAssertionData_ReadsTheFlagsAndTheCounter()
    {
        var authData = Decode(WebAuthnTestVectors.NoneEs256.AuthenticatorData);

        var read = WebAuthnAuthenticatorData.TryRead(
            authData,
            expectsCredential: false,
            out var data
        );

        Assert.True(read);
        Assert.True(data.IsUserPresent);
        Assert.False(data.HasCredential);
        Assert.Equal(0u, data.SignCount);
    }

    [Fact]
    public void TryRead_WithTruncatedData_ReturnsFalse()
    {
        var authData = Decode(WebAuthnTestVectors.NoneEs256.AuthenticatorData);

        var read = WebAuthnAuthenticatorData.TryRead(
            authData.AsMemory(0, 36),
            expectsCredential: false,
            out _
        );

        Assert.False(read);
    }

    [Fact]
    public void TryRead_WithACredentialTheCallerDoesNotExpect_ReturnsFalse()
    {
        _ = WebAuthnAttestationObject.TryReadAuthenticatorData(
            Decode(WebAuthnTestVectors.NoneEs256.AttestationObject),
            out var authData
        );

        var read = WebAuthnAuthenticatorData.TryRead(authData, expectsCredential: false, out _);

        Assert.False(read);
    }

    [Fact]
    public void TryRead_WithoutACredentialTheCallerExpects_ReturnsFalse()
    {
        var authData = Decode(WebAuthnTestVectors.NoneEs256.AuthenticatorData);

        var read = WebAuthnAuthenticatorData.TryRead(authData, expectsCredential: true, out _);

        Assert.False(read);
    }

    #endregion

    #region Client Data Tests

    [Fact]
    public void TryRead_WithTheNoneClientData_ReadsItsMembers()
    {
        var json = Decode(WebAuthnTestVectors.NoneEs256.RegistrationClientDataJson);

        var read = WebAuthnClientData.TryRead(json, out var clientData);

        Assert.True(read);
        Assert.Equal("webauthn.create", clientData.Type);
        Assert.Equal(WebAuthnTestVectors.Origin, clientData.Origin);
        Assert.False(clientData.CrossOrigin);
        Assert.False(clientData.HasTopOrigin);
    }

    [Fact]
    public void TryRead_WithTheCrossOriginClientData_ReadsCrossOriginAsTrue()
    {
        var json = Decode(WebAuthnTestVectors.CrossOriginEs256.AuthenticationClientDataJson);

        var read = WebAuthnClientData.TryRead(json, out var clientData);

        Assert.True(read);
        Assert.True(clientData.CrossOrigin);
    }

    [Fact]
    public void TryRead_WithTheTopOriginClientData_ReportsTheTopOrigin()
    {
        var json = Decode(WebAuthnTestVectors.TopOriginEs256.RegistrationClientDataJson);

        var read = WebAuthnClientData.TryRead(json, out var clientData);

        Assert.True(read);
        Assert.True(clientData.HasTopOrigin);
    }

    [Fact]
    public void TryRead_WithAWrongJsonType_ReturnsFalse()
    {
        var json = SecureEncoding.UTF8.GetBytes(
            """{"type":1,"challenge":"abc","origin":"https://example.org"}"""
        );

        var read = WebAuthnClientData.TryRead(json, out _);

        Assert.False(read);
    }

    [Fact]
    public void TryRead_WithAMissingMember_ReturnsFalse()
    {
        var json = SecureEncoding.UTF8.GetBytes(
            """{"type":"webauthn.get","origin":"https://example.org"}"""
        );

        var read = WebAuthnClientData.TryRead(json, out _);

        Assert.False(read);
    }

    #endregion
}
