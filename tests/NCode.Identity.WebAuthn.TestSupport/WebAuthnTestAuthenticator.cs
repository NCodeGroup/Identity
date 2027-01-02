// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NCode.Buffers;

namespace NCode.Identity.WebAuthn.TestSupport;

/// <summary>
/// Plays a WebAuthn authenticator and the browser that drives it: it holds one ES256 key and one credential identifier,
/// and answers the options of a registration or a sign-in with the response JSON a browser posts.
/// </summary>
public sealed class WebAuthnTestAuthenticator : IDisposable
{
    private const byte UserPresentFlag = 0x01;
    private const byte UserVerifiedFlag = 0x04;
    private const byte BackupEligibleFlag = 0x08;
    private const byte BackedUpFlag = 0x10;
    private const byte AttestedCredentialDataFlag = 0x40;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebAuthnTestAuthenticator"/> class with a new P-256 key and a
    /// random credential identifier.
    /// </summary>
    /// <param name="credentialIdLength">The number of bytes of the credential identifier.</param>
    public WebAuthnTestAuthenticator(int credentialIdLength = 32)
    {
        var credentialId = new byte[credentialIdLength];
        RandomNumberGenerator.Fill(credentialId);
        CredentialId = credentialId;
    }

    private ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>
    /// Gets the credential identifier, the <c>rawId</c> of every response.
    /// </summary>
    public ReadOnlyMemory<byte> CredentialId { get; }

    /// <summary>
    /// Gets or sets the COSE algorithm identifier the credential public key names, ES256 (-7) unless a test names
    /// another over the same P-256 key.
    /// </summary>
    public int CoseAlgorithm { get; set; } = -7;

    /// <summary>
    /// Gets or sets the signature counter written into the authenticator data, big-endian.
    /// </summary>
    public uint SignCount { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the authenticator data carries the user-present flag (UP).
    /// </summary>
    public bool IsUserPresent { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the authenticator data carries the user-verified flag (UV).
    /// </summary>
    public bool IsUserVerified { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the authenticator data carries the backup-eligible flag (BE).
    /// </summary>
    public bool IsBackupEligible { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the authenticator data carries the backed-up flag (BS).
    /// </summary>
    public bool IsBackedUp { get; set; }

    /// <summary>
    /// Gets or sets the user handle a sign-in response carries; an empty value leaves <c>userHandle</c> out.
    /// </summary>
    public ReadOnlyMemory<byte> UserHandle { get; set; }

    /// <summary>
    /// Gets or sets a function that rewrites the client data JSON text before it is encoded and signed, so a test can
    /// forge a wrong challenge, origin or type.
    /// </summary>
    public Func<string, string>? ClientDataMutator { get; set; }

    /// <summary>
    /// Exports the public part of the authenticator's key.
    /// </summary>
    /// <returns>The curve and the public point of the key.</returns>
    public ECParameters ExportPublicKey() => Key.ExportParameters(includePrivateParameters: false);

    /// <summary>
    /// Answers the options of a registration, a <c>PublicKeyCredentialCreationOptionsJSON</c>, with the
    /// <c>RegistrationResponseJSON</c> of a <c>none</c> attestation.
    /// </summary>
    /// <param name="optionsJson">The options, whose <c>challenge</c> and <c>rp.id</c> the response reads.</param>
    /// <param name="origin">The origin the client data names.</param>
    /// <returns>The response JSON, every byte value base64url without padding.</returns>
    public string CreateRegistrationResponse(string optionsJson, string origin)
    {
        var options = JsonElement.Parse(optionsJson);
        var challenge = ReadString(options, "challenge");
        var relyingPartyId = ReadString(options.GetProperty("rp"), "id");
        var clientDataJson = CreateClientDataJson("webauthn.create", challenge, origin);
        var authenticatorData = CreateAuthenticatorData(relyingPartyId, includeCredential: true);
        var attestationObject = CreateAttestationObject(authenticatorData);
        var response = new JsonObject
        {
            ["clientDataJSON"] = Encode(clientDataJson),
            ["attestationObject"] = Encode(attestationObject),
            ["transports"] = new JsonArray { JsonValue.Create("internal") },
        };
        return CreateCredential(response);
    }

    /// <summary>
    /// Answers the options of a sign-in, a <c>PublicKeyCredentialRequestOptionsJSON</c>, with the
    /// <c>AuthenticationResponseJSON</c> whose signature covers the authenticator data and the client data's SHA-256.
    /// </summary>
    /// <param name="optionsJson">The options, whose <c>challenge</c> and <c>rpId</c> the response reads.</param>
    /// <param name="origin">The origin the client data names.</param>
    /// <returns>The response JSON, every byte value base64url without padding.</returns>
    public string CreateAuthenticationResponse(string optionsJson, string origin)
    {
        var options = JsonElement.Parse(optionsJson);
        var challenge = ReadString(options, "challenge");
        var relyingPartyId = ReadString(options, "rpId");
        var clientDataJson = CreateClientDataJson("webauthn.get", challenge, origin);
        var authenticatorData = CreateAuthenticatorData(relyingPartyId, includeCredential: false);
        var clientDataHash = SHA256.HashData(clientDataJson);
        byte[] signedData = [.. authenticatorData, .. clientDataHash];
        var signature = Key.SignData(
            signedData,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence
        );
        var response = new JsonObject
        {
            ["clientDataJSON"] = Encode(clientDataJson),
            ["authenticatorData"] = Encode(authenticatorData),
            ["signature"] = Encode(signature),
        };
        if (!UserHandle.IsEmpty)
        {
            response["userHandle"] = Encode(UserHandle.Span);
        }

        return CreateCredential(response);
    }

    /// <inheritdoc />
    public void Dispose() => Key.Dispose();

    private static string ReadString(JsonElement element, string propertyName) =>
        element.GetProperty(propertyName).GetString()
        ?? throw new InvalidOperationException($"The options hold no '{propertyName}' text.");

    private static string Encode(ReadOnlySpan<byte> bytes) =>
        BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);

    private static byte[] CreateAttestationObject(byte[] authenticatorData)
    {
        var writer = new CborWriter(CborConformanceMode.Ctap2Canonical);
        writer.WriteStartMap(3);
        writer.WriteTextString("fmt");
        writer.WriteTextString("none");
        writer.WriteTextString("attStmt");
        writer.WriteStartMap(0);
        writer.WriteEndMap();
        writer.WriteTextString("authData");
        writer.WriteByteString(authenticatorData);
        writer.WriteEndMap();
        return writer.Encode();
    }

    private string CreateCredential(JsonObject response)
    {
        var id = Encode(CredentialId.Span);
        var credential = new JsonObject
        {
            ["id"] = id,
            ["rawId"] = id,
            ["type"] = "public-key",
            ["response"] = response,
            ["clientExtensionResults"] = new JsonObject(),
        };
        return credential.ToJsonString();
    }

    private byte[] CreateClientDataJson(string type, string challenge, string origin)
    {
        var clientData = new JsonObject
        {
            ["type"] = type,
            ["challenge"] = challenge,
            ["origin"] = origin,
            ["crossOrigin"] = false,
        };
        var text = clientData.ToJsonString();
        var mutated = ClientDataMutator is { } mutator ? mutator(text) : text;
        return SecureEncoding.UTF8.GetBytes(mutated);
    }

    private byte[] CreateAuthenticatorData(string relyingPartyId, bool includeCredential)
    {
        var relyingPartyIdHash = SHA256.HashData(SecureEncoding.UTF8.GetBytes(relyingPartyId));
        var counter = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(counter, SignCount);
        var flags = GetFlags(includeCredential);
        if (!includeCredential)
        {
            return [.. relyingPartyIdHash, flags, .. counter];
        }

        var aaguid = new byte[16];
        var credentialIdLength = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(credentialIdLength, (ushort)CredentialId.Length);
        var credentialId = CredentialId.ToArray();
        var coseKey = CreateCoseKey();
        return
        [
            .. relyingPartyIdHash,
            flags,
            .. counter,
            .. aaguid,
            .. credentialIdLength,
            .. credentialId,
            .. coseKey,
        ];
    }

    private byte GetFlags(bool includeCredential)
    {
        var flags = 0;
        if (IsUserPresent)
        {
            flags |= UserPresentFlag;
        }

        if (IsUserVerified)
        {
            flags |= UserVerifiedFlag;
        }

        if (IsBackupEligible)
        {
            flags |= BackupEligibleFlag;
        }

        if (IsBackedUp)
        {
            flags |= BackedUpFlag;
        }

        if (includeCredential)
        {
            flags |= AttestedCredentialDataFlag;
        }

        return (byte)flags;
    }

    private byte[] CreateCoseKey()
    {
        var parameters = Key.ExportParameters(includePrivateParameters: false);
        var x =
            parameters.Q.X ?? throw new InvalidOperationException("The key has no public point.");
        var y =
            parameters.Q.Y ?? throw new InvalidOperationException("The key has no public point.");
        var writer = new CborWriter(CborConformanceMode.Ctap2Canonical);
        writer.WriteStartMap(5);
        writer.WriteInt32(1);
        writer.WriteInt32(2);
        writer.WriteInt32(3);
        writer.WriteInt32(CoseAlgorithm);
        writer.WriteInt32(-1);
        writer.WriteInt32(1);
        writer.WriteInt32(-2);
        writer.WriteByteString(x);
        writer.WriteInt32(-3);
        writer.WriteByteString(y);
        writer.WriteEndMap();
        return writer.Encode();
    }
}
