// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text.Json;
using NCode.Buffers;
using NCode.Cose;
using NCode.Cose.Keys;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// The default <see cref="IWebAuthnCeremonies"/>, which writes the options of a passkey's registration and sign-in and
/// verifies their responses as Web Authentication §7.1 and §7.2 describe, without attestation.
/// </summary>
// See ADR-1568.
internal sealed class DefaultWebAuthnCeremonies(
    ICoseKeyConverter coseKeyConverter,
    IEnumerable<IWebAuthnSignatureAlgorithm> algorithms
) : IWebAuthnCeremonies
{
    private const int MaxCredentialIdLength = 1023;
    private const long AlgorithmLabel = 3;

    private ICoseKeyConverter CoseKeyConverter { get; } = coseKeyConverter;

    private IReadOnlyList<IWebAuthnSignatureAlgorithm> Algorithms { get; } = [.. algorithms];

    /// <inheritdoc />
    public string CreateRegistrationOptions(WebAuthnRegistrationOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            writer.WriteStartObject("rp");
            writer.WriteString("id", request.RelyingParty.Id);
            writer.WriteString("name", request.RelyingParty.Name);
            writer.WriteEndObject();

            writer.WriteStartObject("user");
            var userId = Encode(request.User.Id.Span);
            writer.WriteString("id", userId);
            writer.WriteString("name", request.User.Name);
            writer.WriteString("displayName", request.User.DisplayName);
            writer.WriteEndObject();

            var challenge = Encode(request.Challenge.Span);
            writer.WriteString("challenge", challenge);

            writer.WriteStartArray("pubKeyCredParams");
            foreach (var algorithm in Algorithms)
            {
                writer.WriteStartObject();
                writer.WriteString("type", "public-key");
                writer.WriteNumber("alg", algorithm.Identifier);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteNumber("timeout", (long)request.Timeout.TotalMilliseconds);
            WriteDescriptors(writer, "excludeCredentials", request.ExcludeCredentials);

            writer.WriteStartObject("authenticatorSelection");
            writer.WriteString("residentKey", "preferred");
            writer.WriteBoolean("requireResidentKey", false);
            writer.WriteString("userVerification", "preferred");
            writer.WriteEndObject();

            writer.WriteString("attestation", "none");
            writer.WriteEndObject();
        }

        return SecureEncoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <inheritdoc />
    public string CreateAuthenticationOptions(WebAuthnAuthenticationOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            var challenge = Encode(request.Challenge.Span);
            writer.WriteString("challenge", challenge);
            writer.WriteNumber("timeout", (long)request.Timeout.TotalMilliseconds);
            writer.WriteString("rpId", request.RelyingPartyId);
            WriteDescriptors(writer, "allowCredentials", request.AllowCredentials);
            writer.WriteString("userVerification", "preferred");
            writer.WriteEndObject();
        }

        return SecureEncoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <inheritdoc />
    public WebAuthnRegistrationResult VerifyRegistration(
        WebAuthnRegistrationVerificationRequest request
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            return VerifyRegistrationCore(request);
        }
        catch (Exception exception) when (IsMalformed(exception))
        {
            return WebAuthnRegistrationResult.Refused(WebAuthnErrors.MalformedResponse);
        }
    }

    /// <inheritdoc />
    public WebAuthnAuthenticationResult VerifyAuthentication(
        WebAuthnAuthenticationVerificationRequest request
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            return VerifyAuthenticationCore(request);
        }
        catch (Exception exception) when (IsMalformed(exception))
        {
            return WebAuthnAuthenticationResult.Refused(WebAuthnErrors.MalformedResponse);
        }
    }

    private WebAuthnRegistrationResult VerifyRegistrationCore(
        WebAuthnRegistrationVerificationRequest request
    )
    {
        var root = JsonElement.Parse(request.Response);
        if (!TryReadCredential(root, out var rawId, out var response))
            return Refuse(WebAuthnErrors.MalformedResponse);

        var clientDataJson = ReadBytes(response, "clientDataJSON");
        var attestationObject = ReadBytes(response, "attestationObject");

        var clientDataError = CheckClientData(
            clientDataJson,
            "webauthn.create",
            request.Challenge,
            request.RelyingParty
        );
        if (clientDataError is not null)
            return Refuse(clientDataError);

        if (
            !WebAuthnAttestationObject.TryReadAuthenticatorData(attestationObject, out var authData)
        )
            return Refuse(WebAuthnErrors.MalformedResponse);

        if (!WebAuthnAuthenticatorData.TryRead(authData, expectsCredential: true, out var data))
            return Refuse(WebAuthnErrors.MalformedResponse);

        var flagsError = CheckAuthenticatorData(data, request.RelyingParty);
        if (flagsError is not null)
            return Refuse(flagsError);

        if (data.CredentialId.Length > MaxCredentialIdLength)
            return Refuse(WebAuthnErrors.CredentialIdTooLong);

        if (!data.CredentialId.Span.SequenceEqual(rawId))
            return Refuse(WebAuthnErrors.MalformedResponse);

        if (!TryReadAlgorithm(data.PublicKey, out var algorithmId))
            return Refuse(WebAuthnErrors.MalformedResponse);

        var algorithm = FindAlgorithm(algorithmId);
        if (algorithm is null)
            return Refuse(WebAuthnErrors.UnsupportedAlgorithm);

        var key = CoseKeyConverter.ReadPublicKey(data.PublicKey);
        if (!algorithm.IsKeyCompatible(key))
            return Refuse(WebAuthnErrors.InvalidPublicKey);

        var credential = new WebAuthnRegisteredCredential
        {
            Id = data.CredentialId,
            PublicKey = data.PublicKey,
            Algorithm = algorithmId,
            SignCount = data.SignCount,
            Transports = ReadTransports(response),
            IsUserVerified = data.IsUserVerified,
            IsBackupEligible = data.IsBackupEligible,
            IsBackedUp = data.IsBackedUp,
            Aaguid = data.Aaguid,
        };
        return WebAuthnRegistrationResult.Verified(credential);

        static WebAuthnRegistrationResult Refuse(string error) =>
            WebAuthnRegistrationResult.Refused(error);
    }

    private WebAuthnAuthenticationResult VerifyAuthenticationCore(
        WebAuthnAuthenticationVerificationRequest request
    )
    {
        var root = JsonElement.Parse(request.Response);
        if (!TryReadCredential(root, out var rawId, out var response))
            return Refuse(WebAuthnErrors.MalformedResponse);

        WebAuthnStoredCredential? stored = null;
        foreach (var candidate in request.AllowedCredentials)
        {
            if (candidate.Id.Span.SequenceEqual(rawId))
            {
                stored = candidate;
                break;
            }
        }

        if (stored is null)
            return Refuse(WebAuthnErrors.UnknownCredential);

        if (response.TryGetProperty("userHandle", out var userHandleElement))
        {
            var userHandleText = userHandleElement.GetString();
            var userHandle = Decode(userHandleText);
            if (!userHandle.AsSpan().SequenceEqual(request.UserHandle.Span))
                return Refuse(WebAuthnErrors.UserHandleMismatch);
        }

        var clientDataJson = ReadBytes(response, "clientDataJSON");
        var authenticatorData = ReadBytes(response, "authenticatorData");
        var signature = ReadBytes(response, "signature");

        var clientDataError = CheckClientData(
            clientDataJson,
            "webauthn.get",
            request.Challenge,
            request.RelyingParty
        );
        if (clientDataError is not null)
            return Refuse(clientDataError);

        if (
            !WebAuthnAuthenticatorData.TryRead(
                authenticatorData,
                expectsCredential: false,
                out var data
            )
        )
            return Refuse(WebAuthnErrors.MalformedResponse);

        var flagsError = CheckAuthenticatorData(data, request.RelyingParty);
        if (flagsError is not null)
            return Refuse(flagsError);

        if (data.IsBackupEligible != stored.IsBackupEligible)
            return Refuse(WebAuthnErrors.BackupEligibilityChanged);

        if (!IsSignatureValid(stored.PublicKey, authenticatorData, clientDataJson, signature))
            return Refuse(WebAuthnErrors.InvalidSignature);

        if ((stored.SignCount != 0 || data.SignCount != 0) && data.SignCount <= stored.SignCount)
            return Refuse(WebAuthnErrors.SignatureCounterNotAdvanced);

        var credential = new WebAuthnAssertedCredential
        {
            Id = stored.Id,
            SignCount = data.SignCount,
            IsUserVerified = data.IsUserVerified,
            IsBackedUp = data.IsBackedUp,
        };
        return WebAuthnAuthenticationResult.Verified(credential);

        static WebAuthnAuthenticationResult Refuse(string error) =>
            WebAuthnAuthenticationResult.Refused(error);
    }

    private bool IsSignatureValid(
        ReadOnlyMemory<byte> publicKey,
        byte[] authenticatorData,
        byte[] clientDataJson,
        byte[] signature
    )
    {
        if (!TryReadAlgorithm(publicKey, out var algorithmId))
            return false;

        var algorithm = FindAlgorithm(algorithmId);
        if (algorithm is null)
            return false;

        try
        {
            var key = CoseKeyConverter.ReadPublicKey(publicKey);
            if (!algorithm.IsKeyCompatible(key))
                return false;

            var clientDataHash = SHA256.HashData(clientDataJson);
            byte[] signedData = [.. authenticatorData, .. clientDataHash];
            return algorithm.Verify(key, signedData, signature);
        }
        catch (CoseException)
        {
            return false;
        }
    }

    private static string? CheckClientData(
        byte[] clientDataJson,
        string expectedType,
        ReadOnlyMemory<byte> expectedChallenge,
        WebAuthnRelyingParty relyingParty
    )
    {
        if (!WebAuthnClientData.TryRead(clientDataJson, out var clientData))
            return WebAuthnErrors.MalformedResponse;

        if (!string.Equals(clientData.Type, expectedType, StringComparison.Ordinal))
            return WebAuthnErrors.WrongType;

        if (!BinaryTextEncoding.IsValid(clientData.Challenge, BinaryTextFormat.Base64UrlStrict))
            return WebAuthnErrors.ChallengeMismatch;

        var challenge = Decode(clientData.Challenge);
        if (!CryptographicOperations.FixedTimeEquals(challenge, expectedChallenge.Span))
            return WebAuthnErrors.ChallengeMismatch;

        if (!string.Equals(clientData.Origin, relyingParty.Origin, StringComparison.Ordinal))
            return WebAuthnErrors.OriginMismatch;

        if (clientData.CrossOrigin || clientData.HasTopOrigin)
            return WebAuthnErrors.CrossOrigin;

        return null;
    }

    private static string? CheckAuthenticatorData(
        WebAuthnAuthenticatorData data,
        WebAuthnRelyingParty relyingParty
    )
    {
        var relyingPartyIdBytes = SecureEncoding.UTF8.GetBytes(relyingParty.Id);
        var expectedHash = SHA256.HashData(relyingPartyIdBytes);
        if (!CryptographicOperations.FixedTimeEquals(data.RpIdHash.Span, expectedHash))
            return WebAuthnErrors.RelyingPartyMismatch;

        if (!data.IsUserPresent)
            return WebAuthnErrors.UserNotPresent;

        if (data.IsBackedUp && !data.IsBackupEligible)
            return WebAuthnErrors.InvalidBackupFlags;

        return null;
    }

    private static bool TryReadCredential(
        JsonElement root,
        out byte[] rawId,
        out JsonElement response
    )
    {
        rawId = [];
        response = default;

        var type = root.GetProperty("type").GetString();
        if (!string.Equals(type, "public-key", StringComparison.Ordinal))
            return false;

        var id = root.GetProperty("id").GetString();
        var rawIdText = root.GetProperty("rawId").GetString();
        if (id is null || !string.Equals(id, rawIdText, StringComparison.Ordinal))
            return false;

        rawId = Decode(rawIdText);
        response = root.GetProperty("response");
        return response.ValueKind == JsonValueKind.Object;
    }

    private static IReadOnlyList<string> ReadTransports(JsonElement response)
    {
        if (
            !response.TryGetProperty("transports", out var transports)
            || transports.ValueKind != JsonValueKind.Array
        )
            return [];

        var list = new List<string>();
        foreach (var item in transports.EnumerateArray())
        {
            var value = item.GetString();
            if (!string.IsNullOrEmpty(value))
                list.Add(value);
        }

        return list;
    }

    private static bool TryReadAlgorithm(ReadOnlyMemory<byte> coseKey, out int algorithm)
    {
        algorithm = 0;
        var reader = new CborReader(coseKey, CborConformanceMode.Lax);
        reader.ReadStartMap();

        while (reader.PeekState() != CborReaderState.EndMap)
        {
            var state = reader.PeekState();
            if (state is not (CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger))
            {
                reader.SkipValue();
                reader.SkipValue();
                continue;
            }

            var label = reader.ReadInt64();
            var valueState = reader.PeekState();
            if (
                label == AlgorithmLabel
                && valueState is CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger
            )
            {
                algorithm = reader.ReadInt32();
                return true;
            }

            reader.SkipValue();
        }

        return false;
    }

    private IWebAuthnSignatureAlgorithm? FindAlgorithm(int identifier)
    {
        foreach (var algorithm in Algorithms)
        {
            if (algorithm.Identifier == identifier)
                return algorithm;
        }

        return null;
    }

    private static void WriteDescriptors(
        Utf8JsonWriter writer,
        string propertyName,
        IReadOnlyList<WebAuthnCredentialDescriptor> descriptors
    )
    {
        writer.WriteStartArray(propertyName);
        foreach (var descriptor in descriptors)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "public-key");
            var id = Encode(descriptor.Id.Span);
            writer.WriteString("id", id);
            writer.WriteStartArray("transports");
            foreach (var transport in descriptor.Transports)
            {
                writer.WriteStringValue(transport);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static byte[] ReadBytes(JsonElement element, string name)
    {
        var property = element.GetProperty(name);
        var text = property.GetString();
        return Decode(text);
    }

    private static string Encode(ReadOnlySpan<byte> bytes) =>
        BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);

    private static byte[] Decode(string? text)
    {
        if (text is null)
            throw new FormatException("The value is not a string.");

        return BinaryTextEncoding.DecodeToArray(text, BinaryTextFormat.Base64UrlStrict);
    }

    private static bool IsMalformed(Exception exception) =>
        exception
            is JsonException
                or FormatException
                or CborContentException
                or InvalidOperationException
                or KeyNotFoundException
                or CoseException;
}
