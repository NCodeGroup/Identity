// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using NCode.Jose.JsonWebKeys;
using NCode.Jwk;
using NCode.Secrets.Keys;
using NCode.Secrets.KeyTypes;

namespace NCode.Identity.OpenId.Client.Keys;

/// <summary>
/// Imports the public signature verification keys of a provider's JSON Web Key Set through the registered JSON Web Key
/// projections and secret key types. A set that carries private or symmetric key material is refused as a whole,
/// because a provider must publish public keys only; a key that is merely not usable for verification is skipped.
/// </summary>
internal class ProviderKeySetImporter(
    ISecretKeyTypeCatalog secretKeyTypeCatalog,
    IJsonWebKeyProjectionCatalog jsonWebKeyProjectionCatalog
)
{
    private ISecretKeyTypeCatalog SecretKeyTypeCatalog { get; } = secretKeyTypeCatalog;
    private IJsonWebKeyProjectionCatalog JsonWebKeyProjectionCatalog { get; } =
        jsonWebKeyProjectionCatalog;

    /// <summary>
    /// Imports the verification keys of the specified JSON Web Key Set.
    /// </summary>
    public bool TryImport(
        JsonElement keySet,
        [NotNullWhen(true)] out List<SecretKey>? keys,
        [NotNullWhen(false)] out string? error
    )
    {
        keys = null;

        // A set with a private member anywhere is refused as a whole; a key that is not a JSON object or breaks a rule
        // of its key type is skipped.
        // See NCodeGroup/Jose ADR-1715: https://github.com/NCodeGroup/Jose/blob/v1.6.3/docs/decisions/1715-the-projection-catalog-exports-and-imports-public-json-web-keys-and-sets-through-public-members.md
        if (
            !JsonWebKeyProjectionCatalog.TryReadJsonWebKeySet(
                keySet,
                JsonWebKeySetReadMode.Lenient,
                out var jsonWebKeySet
            )
        )
        {
            error =
                "The JSON Web Key Set is not an object with a 'keys' array, or it contains private key material.";
            return false;
        }

        var imported = new List<SecretKey>();
        var keyIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var jwk in jsonWebKeySet.Keys)
        {
            if (string.Equals(jwk.KeyType, JsonWebKeyTypes.Oct, StringComparison.Ordinal))
            {
                error = "The JSON Web Key Set must not contain private or symmetric key material.";
                return false;
            }

            if (
                jwk.PublicKeyUse is { } use
                && !string.Equals(use, JsonWebKeyUses.Signature, StringComparison.Ordinal)
            )
                continue;

            if (
                jwk.KeyOperations is { } operations
                && !operations.Contains(JsonWebKeyOperations.Verify, StringComparer.Ordinal)
            )
                continue;

            var element = jwk.AsElement();
            var result = JsonWebKeyProjectionCatalog.ImportPublicKey(SecretKeyTypeCatalog, element);
            if (result is not { IsValid: true, SecretKey: { } secretKey })
                continue;

            if (jwk.KeyId is { } keyId && !keyIds.Add(keyId))
            {
                error = "The JSON Web Key Set contains more than one key with the same 'kid'.";
                return false;
            }

            imported.Add(secretKey);
        }

        if (imported.Count == 0)
        {
            error = "The JSON Web Key Set contains no usable signature verification key.";
            return false;
        }

        keys = imported;
        error = null;
        return true;
    }
}
