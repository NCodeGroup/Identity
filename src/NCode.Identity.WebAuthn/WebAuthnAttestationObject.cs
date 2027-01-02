// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Formats.Cbor;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// The attestation object of Web Authentication §6.5, read only as far as its authenticator data.
/// </summary>
// See ADR-1568.
internal static class WebAuthnAttestationObject
{
    /// <summary>
    /// Reads the authenticator data of an attestation object, and skips its attestation statement.
    /// </summary>
    /// <param name="cbor">The CBOR encoded attestation object.</param>
    /// <param name="authData">The authenticator data, or empty when this method returns
    /// <see langword="false"/>.</param>
    /// <returns>
    /// <see langword="false"/> when the object is not a map of a text <c>fmt</c>, a map <c>attStmt</c> and a byte
    /// string <c>authData</c>.
    /// </returns>
    public static bool TryReadAuthenticatorData(
        ReadOnlyMemory<byte> cbor,
        out ReadOnlyMemory<byte> authData
    )
    {
        authData = ReadOnlyMemory<byte>.Empty;

        byte[]? authDataBytes = null;
        var hasFormat = false;
        var hasStatement = false;

        try
        {
            var reader = new CborReader(cbor, CborConformanceMode.Lax);
            reader.ReadStartMap();

            while (reader.PeekState() != CborReaderState.EndMap)
            {
                var key = reader.ReadTextString();
                switch (key)
                {
                    case "fmt":
                        reader.ReadTextString();
                        hasFormat = true;
                        break;

                    case "attStmt":
                        if (reader.PeekState() != CborReaderState.StartMap)
                            return false;
                        reader.SkipValue();
                        hasStatement = true;
                        break;

                    case "authData":
                        authDataBytes = reader.ReadByteString();
                        break;

                    default:
                        reader.SkipValue();
                        break;
                }
            }

            reader.ReadEndMap();
            if (reader.BytesRemaining != 0)
                return false;
        }
        catch (Exception exception)
            when (exception is CborContentException or InvalidOperationException)
        {
            return false;
        }

        if (!hasFormat || !hasStatement || authDataBytes is null)
            return false;

        authData = authDataBytes;
        return true;
    }
}
