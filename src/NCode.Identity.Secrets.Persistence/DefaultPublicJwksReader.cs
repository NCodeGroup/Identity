// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using NCode.Jose.JsonWebKeys;
using NCode.Secrets.Keys;
using NCode.Secrets.KeyTypes;

namespace NCode.Identity.Secrets.Persistence;

/// <summary>
/// Provides the default implementation of <see cref="IPublicJwksReader"/>. The set is read strictly by the projection
/// catalog's <c>TryReadJsonWebKeySet</c>, which refuses private or symmetric key material, and each key is imported as
/// a verification-only secret key by its <c>ImportPublicKey</c>.
/// </summary>
internal sealed class DefaultPublicJwksReader(
    IJsonWebKeyProjectionCatalog jsonWebKeyProjectionCatalog,
    ISecretKeyTypeCatalog secretKeyTypeCatalog
) : IPublicJwksReader
{
    /// <summary>
    /// The error returned when the set can't be read.
    /// </summary>
    private const string KeySetError =
        "The JSON Web Key Set must be a JSON object with a non-empty 'keys' array of JSON objects, each with a 'kty' member and no private or symmetric key material.";

    private IJsonWebKeyProjectionCatalog JsonWebKeyProjectionCatalog { get; } =
        jsonWebKeyProjectionCatalog;
    private ISecretKeyTypeCatalog SecretKeyTypeCatalog { get; } = secretKeyTypeCatalog;

    /// <inheritdoc />
    public bool TryRead(
        JsonElement jwks,
        [NotNullWhen(true)] out IReadOnlyList<SecretKey>? keys,
        [NotNullWhen(false)] out string? error
    )
    {
        keys = null;

        if (
            !JsonWebKeyProjectionCatalog.TryReadJsonWebKeySet(
                jwks,
                JsonWebKeySetReadMode.Strict,
                out var keySet
            )
            || keySet.Keys.Length == 0
        )
        {
            error = KeySetError;
            return false;
        }

        var keyIds = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SecretKey>();
        foreach (var jwk in keySet.Keys)
        {
            var kid = jwk.KeyId;
            if (string.IsNullOrEmpty(kid))
            {
                error = "Every key in the JSON Web Key Set must have a 'kid'.";
                return false;
            }

            if (!keyIds.Add(kid))
            {
                error = $"The 'kid' value '{kid}' is not unique within the JSON Web Key Set.";
                return false;
            }

            var element = jwk.AsElement();
            var import = JsonWebKeyProjectionCatalog.ImportPublicKey(SecretKeyTypeCatalog, element);
            if (import.FailureCode == JsonWebKeyImportFailureCodes.UnsupportedKeyType)
            {
                error = $"The key type '{jwk.KeyType}' is not supported.";
                return false;
            }

            if (import is not { IsValid: true, SecretKey: { } secretKey })
            {
                var reason = import.Exception?.Message ?? import.FailureReason;
                error = $"The key '{kid}' is invalid: {reason}";
                return false;
            }

            result.Add(secretKey);
        }

        keys = result;
        error = null;
        return true;
    }
}
