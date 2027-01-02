// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Formats.Cbor;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// The authenticator data of Web Authentication §6.1: the relying party ID hash, the flags, the signature counter and,
/// when the authenticator attests a credential, the credential's AAGUID, identifier and public key.
/// </summary>
internal readonly record struct WebAuthnAuthenticatorData
{
    private const byte UserPresentFlag = 0x01;
    private const byte UserVerifiedFlag = 0x04;
    private const byte BackupEligibleFlag = 0x08;
    private const byte BackedUpFlag = 0x10;
    private const byte CredentialFlag = 0x40;
    private const byte ExtensionsFlag = 0x80;

    private const int RpIdHashLength = 32;
    private const int FixedLength = RpIdHashLength + 1 + sizeof(uint);
    private const int AaguidLength = 16;

    /// <summary>
    /// Gets the SHA-256 hash of the relying party ID, 32 bytes.
    /// </summary>
    public ReadOnlyMemory<byte> RpIdHash { get; init; }

    /// <summary>
    /// Gets the flags byte.
    /// </summary>
    public byte Flags { get; init; }

    /// <summary>
    /// Gets the signature counter.
    /// </summary>
    public uint SignCount { get; init; }

    /// <summary>
    /// Gets the AAGUID of the authenticator, or <see cref="Guid.Empty"/> when the data attests no credential.
    /// </summary>
    public Guid Aaguid { get; init; }

    /// <summary>
    /// Gets the credential's identifier, or empty when the data attests no credential.
    /// </summary>
    public ReadOnlyMemory<byte> CredentialId { get; init; }

    /// <summary>
    /// Gets the COSE encoded public key, or empty when the data attests no credential.
    /// </summary>
    public ReadOnlyMemory<byte> PublicKey { get; init; }

    /// <summary>
    /// Gets a value that indicates whether the user was present.
    /// </summary>
    public bool IsUserPresent => (Flags & UserPresentFlag) != 0;

    /// <summary>
    /// Gets a value that indicates whether the user was verified.
    /// </summary>
    public bool IsUserVerified => (Flags & UserVerifiedFlag) != 0;

    /// <summary>
    /// Gets a value that indicates whether the credential can be backed up.
    /// </summary>
    public bool IsBackupEligible => (Flags & BackupEligibleFlag) != 0;

    /// <summary>
    /// Gets a value that indicates whether the credential is backed up.
    /// </summary>
    public bool IsBackedUp => (Flags & BackedUpFlag) != 0;

    /// <summary>
    /// Gets a value that indicates whether the data attests a credential.
    /// </summary>
    public bool HasCredential => (Flags & CredentialFlag) != 0;

    /// <summary>
    /// Gets a value that indicates whether extension data follows.
    /// </summary>
    public bool HasExtensions => (Flags & ExtensionsFlag) != 0;

    /// <summary>
    /// Reads authenticator data.
    /// </summary>
    /// <param name="data">The authenticator data.</param>
    /// <param name="expectsCredential">Whether the data must attest a credential.</param>
    /// <param name="value">The data read, or the default value when this method returns
    /// <see langword="false"/>.</param>
    /// <returns>
    /// <see langword="false"/> when the data is short, a length runs past it, it attests a credential that
    /// <paramref name="expectsCredential"/> does not expect or the reverse, or anything but one map of extensions
    /// follows when the extensions flag is set.
    /// </returns>
    public static bool TryRead(
        ReadOnlyMemory<byte> data,
        bool expectsCredential,
        out WebAuthnAuthenticatorData value
    )
    {
        value = default;

        var span = data.Span;
        if (span.Length < FixedLength)
            return false;

        var flags = span[RpIdHashLength];
        var hasCredential = (flags & CredentialFlag) != 0;
        if (hasCredential != expectsCredential)
            return false;

        var signCountSpan = span.Slice(RpIdHashLength + 1, sizeof(uint));
        var signCount = BinaryPrimitives.ReadUInt32BigEndian(signCountSpan);
        var offset = FixedLength;

        var aaguid = Guid.Empty;
        var credentialId = ReadOnlyMemory<byte>.Empty;
        var publicKey = ReadOnlyMemory<byte>.Empty;

        if (hasCredential)
        {
            if (span.Length - offset < AaguidLength + sizeof(ushort))
                return false;

            var aaguidSpan = span.Slice(offset, AaguidLength);
            aaguid = new Guid(aaguidSpan, bigEndian: true);
            offset += AaguidLength;

            var idLengthSpan = span.Slice(offset, sizeof(ushort));
            int idLength = BinaryPrimitives.ReadUInt16BigEndian(idLengthSpan);
            offset += sizeof(ushort);

            if (span.Length - offset < idLength)
                return false;

            credentialId = data.Slice(offset, idLength);
            offset += idLength;

            if (!TryMeasureItem(data[offset..], out var keyLength))
                return false;

            publicKey = data.Slice(offset, keyLength);
            offset += keyLength;
        }

        if ((flags & ExtensionsFlag) != 0)
        {
            if (!TryReadExtensions(data[offset..]))
                return false;
        }
        else if (offset != span.Length)
        {
            return false;
        }

        value = new WebAuthnAuthenticatorData
        {
            RpIdHash = data[..RpIdHashLength],
            Flags = flags,
            SignCount = signCount,
            Aaguid = aaguid,
            CredentialId = credentialId,
            PublicKey = publicKey,
        };
        return true;
    }

    private static bool TryMeasureItem(ReadOnlyMemory<byte> data, out int length)
    {
        length = 0;
        try
        {
            var reader = new CborReader(data, CborConformanceMode.Lax);
            reader.SkipValue();
            length = data.Length - reader.BytesRemaining;
            return length > 0;
        }
        catch (Exception exception)
            when (exception is CborContentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryReadExtensions(ReadOnlyMemory<byte> data)
    {
        try
        {
            var reader = new CborReader(data, CborConformanceMode.Lax);
            if (reader.PeekState() != CborReaderState.StartMap)
                return false;

            reader.SkipValue();
            return reader.BytesRemaining == 0;
        }
        catch (Exception exception)
            when (exception is CborContentException or InvalidOperationException)
        {
            return false;
        }
    }
}
