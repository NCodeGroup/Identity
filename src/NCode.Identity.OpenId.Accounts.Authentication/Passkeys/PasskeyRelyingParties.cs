// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using NCode.Buffers;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.WebAuthn;

namespace NCode.Identity.OpenId.Accounts.Authentication.Passkeys;

/// <summary>
/// Derives the relying party of a tenant's passkeys and the identifiers a passkey is stored and registered with.
/// </summary>
// See ADR-1568.
internal static class PasskeyRelyingParties
{
    /// <summary>
    /// Creates the relying party of a tenant from its issuer.
    /// </summary>
    /// <param name="openIdContext">The context of the current request.</param>
    /// <param name="relyingParty">The relying party, when the tenant's issuer has a host name.</param>
    /// <returns><see langword="false"/> when the issuer's host is an IP address, which WebAuthn refuses.</returns>
    public static bool TryCreate(
        OpenIdContext openIdContext,
        [NotNullWhen(true)] out WebAuthnRelyingParty? relyingParty
    )
    {
        var uri = new Uri(openIdContext.Tenant.Issuer);
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            relyingParty = null;
            return false;
        }

        var id = uri.IdnHost.ToLowerInvariant();
        var displayName = TenantDisplayNames.GetOrDefault(
            openIdContext.Tenant.SettingsProvider.Collection
        );

        relyingParty = new WebAuthnRelyingParty
        {
            Id = id,
            Name = displayName ?? id,
            Origin = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant(),
        };
        return true;
    }

    /// <summary>
    /// Creates the user handle a passkey is registered with for a local account.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="localAccountId">The identifier of the local account.</param>
    /// <returns>The SHA-256 digest of the three values, each preceded by its length.</returns>
    public static byte[] CreateUserId(string tenantId, string connectionId, string localAccountId)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendValue(hash, tenantId);
        AppendValue(hash, connectionId);
        AppendValue(hash, localAccountId);
        return hash.GetHashAndReset();
    }

    /// <summary>
    /// Creates the external identifier a passkey credential is stored under.
    /// </summary>
    /// <param name="credentialId">The WebAuthn credential identifier.</param>
    /// <returns>The base64url encoding of the identifier's SHA-256 digest.</returns>
    public static string CreateExternalId(ReadOnlySpan<byte> credentialId)
    {
        var digest = SHA256.HashData(credentialId);
        return BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
    }

    private static void AppendValue(IncrementalHash hash, string value)
    {
        var bytes = SecureEncoding.UTF8.GetBytes(value);

        Span<byte> prefix = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(prefix, bytes.Length);

        hash.AppendData(prefix);
        hash.AppendData(bytes);
    }
}
