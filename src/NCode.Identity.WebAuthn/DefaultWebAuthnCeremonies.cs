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
    /// <summary>
    /// The longest credential identifier in bytes that a registration accepts.
    /// </summary>
    private const int MaxCredentialIdLength = 1023;

    /// <summary>
    /// The COSE key label of the algorithm identifier.
    /// </summary>
    private const long AlgorithmLabel = 3;

    /// <summary>
    /// The credential type that the options and the responses carry.
    /// </summary>
    private const string PublicKeyType = "public-key";

    /// <summary>
    /// The value that asks for a capability without requiring it.
    /// </summary>
    private const string PreferredRequirement = "preferred";

    /// <summary>
    /// The member of a response that holds the client data.
    /// </summary>
    private const string ClientDataJsonMember = "clientDataJSON";

    /// <summary>
    /// The client data type of a registration.
    /// </summary>
    private const string CreateType = "webauthn.create";

    /// <summary>
    /// The client data type of a sign-in. It is not named <c>GetType</c>, which would hide
    /// <see cref="object.GetType"/>.
    /// </summary>
    private const string SignInType = "webauthn.get";

    /// <summary>
    /// Gets the converter that reads the public key a credential registers.
    /// </summary>
    private ICoseKeyConverter CoseKeyConverter { get; } = coseKeyConverter;

    /// <summary>
    /// Gets the signature algorithms that the ceremonies offer and accept.
    /// </summary>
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
                writer.WriteString("type", PublicKeyType);
                writer.WriteNumber("alg", algorithm.Identifier);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteNumber("timeout", (long)request.Timeout.TotalMilliseconds);
            WriteDescriptors(writer, "excludeCredentials", request.ExcludeCredentials);

            writer.WriteStartObject("authenticatorSelection");
            writer.WriteString("residentKey", PreferredRequirement);
            writer.WriteBoolean("requireResidentKey", false);
            writer.WriteString("userVerification", PreferredRequirement);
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
            writer.WriteString("userVerification", PreferredRequirement);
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

    /// <summary>
    /// Verifies a registration response and reads the credential it registers.
    /// </summary>
    /// <param name="request">The request that holds the challenge, the relying party and the response.</param>
    /// <returns>The verified credential, or the reason the response is refused.</returns>
    private WebAuthnRegistrationResult VerifyRegistrationCore(
        WebAuthnRegistrationVerificationRequest request
    )
    {
        var root = JsonElement.Parse(request.Response);
        if (!TryReadCredential(root, out var rawId, out var response))
            return Refuse(WebAuthnErrors.MalformedResponse);

        var clientDataJson = ReadBytes(response, ClientDataJsonMember);
        var attestationObject = ReadBytes(response, "attestationObject");

        var clientDataError = CheckClientData(
            clientDataJson,
            CreateType,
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

    /// <summary>
    /// Verifies a sign-in response against the credential that was registered.
    /// </summary>
    /// <param name="request">The request that holds the challenge, the relying party, the stored credential and the
    /// response.</param>
    /// <returns>The verified credential, or the reason the response is refused.</returns>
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

        var clientDataJson = ReadBytes(response, ClientDataJsonMember);
        var authenticatorData = ReadBytes(response, "authenticatorData");
        var signature = ReadBytes(response, "signature");

        var clientDataError = CheckClientData(
            clientDataJson,
            SignInType,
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

    /// <summary>
    /// Checks the signature over the authenticator data and the hash of the client data.
    /// </summary>
    /// <param name="publicKey">The COSE public key of the credential.</param>
    /// <param name="authenticatorData">The authenticator data that was signed.</param>
    /// <param name="clientDataJson">The client data whose hash was signed.</param>
    /// <param name="signature">The signature to check.</param>
    /// <returns><see langword="true"/> when the algorithm is registered, accepts the key and verifies the signature;
    /// otherwise, <see langword="false"/>.</returns>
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

    /// <summary>
    /// Checks the client data of a response for its type, challenge and origin.
    /// </summary>
    /// <param name="clientDataJson">The client data of the response.</param>
    /// <param name="expectedType">The type the ceremony requires.</param>
    /// <param name="expectedChallenge">The challenge that was issued.</param>
    /// <param name="relyingParty">The relying party whose origin is required.</param>
    /// <returns>The error that refuses the client data, or <see langword="null"/> when it passes.</returns>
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

    /// <summary>
    /// Checks the authenticator data for the relying party, user presence and the backup flags.
    /// </summary>
    /// <param name="data">The authenticator data of the response.</param>
    /// <param name="relyingParty">The relying party whose identifier the data must hash.</param>
    /// <returns>The error that refuses the data, or <see langword="null"/> when it passes.</returns>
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

    /// <summary>
    /// Reads the type, identifier and response of a credential.
    /// </summary>
    /// <param name="root">The credential that the client returned.</param>
    /// <param name="rawId">The decoded identifier of the credential.</param>
    /// <param name="response">The response member of the credential.</param>
    /// <returns><see langword="true"/> when the type is a public key, the identifiers agree and the response is an
    /// object; otherwise, <see langword="false"/>.</returns>
    private static bool TryReadCredential(
        JsonElement root,
        out byte[] rawId,
        out JsonElement response
    )
    {
        rawId = [];
        response = default;

        var type = root.GetProperty("type").GetString();
        if (!string.Equals(type, PublicKeyType, StringComparison.Ordinal))
            return false;

        var id = root.GetProperty("id").GetString();
        var rawIdText = root.GetProperty("rawId").GetString();
        if (id is null || !string.Equals(id, rawIdText, StringComparison.Ordinal))
            return false;

        rawId = Decode(rawIdText);
        response = root.GetProperty("response");
        return response.ValueKind == JsonValueKind.Object;
    }

    /// <summary>
    /// Reads the transports that the authenticator reports.
    /// </summary>
    /// <param name="response">The response of the credential.</param>
    /// <returns>The transports, or an empty list when the response names none.</returns>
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

    /// <summary>
    /// Reads the algorithm identifier from a COSE key.
    /// </summary>
    /// <param name="coseKey">The COSE key.</param>
    /// <param name="algorithm">The algorithm identifier.</param>
    /// <returns><see langword="true"/> when the key names an integer algorithm; otherwise, <see langword="false"/>.
    /// </returns>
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

    /// <summary>
    /// Finds the registered algorithm that has an identifier.
    /// </summary>
    /// <param name="identifier">The COSE algorithm identifier.</param>
    /// <returns>The algorithm, or <see langword="null"/> when none is registered.</returns>
    private IWebAuthnSignatureAlgorithm? FindAlgorithm(int identifier)
    {
        foreach (var algorithm in Algorithms)
        {
            if (algorithm.Identifier == identifier)
                return algorithm;
        }

        return null;
    }

    /// <summary>
    /// Writes an array of credential descriptors.
    /// </summary>
    /// <param name="writer">The writer of the options.</param>
    /// <param name="propertyName">The name of the array.</param>
    /// <param name="descriptors">The descriptors to write.</param>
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
            writer.WriteString("type", PublicKeyType);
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

    /// <summary>
    /// Reads a Base64Url member of a JSON object as bytes.
    /// </summary>
    /// <param name="element">The object.</param>
    /// <param name="name">The name of the member.</param>
    /// <returns>The decoded bytes.</returns>
    private static byte[] ReadBytes(JsonElement element, string name)
    {
        var property = element.GetProperty(name);
        var text = property.GetString();
        return Decode(text);
    }

    /// <summary>
    /// Encodes bytes as strict Base64Url.
    /// </summary>
    /// <param name="bytes">The bytes to encode.</param>
    /// <returns>The encoded text.</returns>
    private static string Encode(ReadOnlySpan<byte> bytes) =>
        BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);

    /// <summary>
    /// Decodes strict Base64Url text.
    /// </summary>
    /// <param name="text">The text to decode.</param>
    /// <returns>The decoded bytes.</returns>
    private static byte[] Decode(string? text)
    {
        if (text is null)
            throw new FormatException("The value is not a string.");

        return BinaryTextEncoding.DecodeToArray(text, BinaryTextFormat.Base64UrlStrict);
    }

    /// <summary>
    /// Determines whether an exception means that a response is malformed.
    /// </summary>
    /// <param name="exception">The exception that reading the response threw.</param>
    /// <returns><see langword="true"/> when the response is malformed; otherwise, <see langword="false"/>.</returns>
    private static bool IsMalformed(Exception exception) =>
        exception
            is JsonException
                or FormatException
                or CborContentException
                or InvalidOperationException
                or KeyNotFoundException
                or CoseException;
}
