// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// Stands in for the REST API of one Azure Key Vault with soft delete, as the Azure SDK calls it: it holds
/// elliptic-curve keys in memory, each with its versions, lists the keys and their versions, creates, reads and updates
/// versions, and deletes whole keys. A deleted key is no longer listed or read, and it holds its name, so creating a
/// key under that name is refused with a conflict.
/// </summary>
/// <param name="createdWhen">When every key version the vault creates says it was created.</param>
public sealed class KeyVaultHttpMessageHandler(DateTimeOffset createdWhen) : HttpMessageHandler
{
    /// <summary>
    /// The URI of the vault.
    /// </summary>
    public const string VaultUri = "https://contoso.vault.azure.net";

    private Lock SyncLock { get; } = new();

    private OrderedDictionary<string, List<KeyVersion>> Keys { get; } = new(StringComparer.Ordinal);

    private OrderedDictionary<string, List<KeyVersion>> DeletedKeys { get; } =
        new(StringComparer.Ordinal);

    private DateTimeOffset CreatedWhen { get; } = createdWhen;

    /// <summary>
    /// Gets or sets a value indicating whether the vault refuses to delete a key, as it does for an identity that lacks
    /// the <c>delete</c> key permission.
    /// </summary>
    public bool RefusesDeletion { get; set; }

    /// <summary>
    /// Gets the name of every key that the vault holds, without the deleted ones, in the order they were created.
    /// </summary>
    public IReadOnlyList<string> KeyNames
    {
        get
        {
            lock (SyncLock)
            {
                return [.. Keys.Keys];
            }
        }
    }

    /// <summary>
    /// Gets the name of every deleted key that the vault keeps.
    /// </summary>
    public IReadOnlyList<string> DeletedKeyNames
    {
        get
        {
            lock (SyncLock)
            {
                return [.. DeletedKeys.Keys];
            }
        }
    }

    /// <summary>
    /// Gets whether each version of a key that the vault holds is enabled, in the order the versions were created.
    /// </summary>
    /// <param name="name">The name of the key.</param>
    /// <returns>Whether each version is enabled.</returns>
    public IReadOnlyList<bool> GetVersionStates(string name)
    {
        lock (SyncLock)
        {
            return [.. Keys[name].Select(version => version.Enabled)];
        }
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        // The SDK sends its first call to a vault without a token or the call's body, and repeats it with both once the
        // vault answers with a challenge that names the authority and the resource of the token.
        if (request.Headers.Authorization is null)
        {
            var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            challenge.Headers.WwwAuthenticate.Add(
                new AuthenticationHeaderValue(
                    "Bearer",
                    "authorization=\"https://login.microsoftonline.com/contoso\", resource=\"https://vault.azure.net\""
                )
            );
            return challenge;
        }

        var body = request.Content is null
            ? null
            : await request.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        lock (SyncLock)
        {
            return (request.Method.Method, segments) switch
            {
                ("GET", ["keys"]) => ListKeys(),
                ("POST", ["keys", var name, "create"]) => CreateKey(name, body),
                ("GET", ["keys", var name, "versions"]) => ListVersions(name),
                ("GET", ["keys", var name, var id]) => GetVersion(name, id),
                ("PATCH", ["keys", var name, var id]) => UpdateVersion(name, id, body),
                ("DELETE", ["keys", var name]) => DeleteKey(name),
                _ => throw new InvalidOperationException(
                    $"The vault does not serve '{request.Method} {path}'."
                ),
            };
        }
    }

    private HttpResponseMessage ListKeys() =>
        CreateList(Keys.Select(key => CreateItem($"{VaultUri}/keys/{key.Key}", key.Value[^1])));

    private HttpResponseMessage ListVersions(string name) =>
        Keys.TryGetValue(name, out var versions)
            ? CreateList(versions.Select(version => CreateItem(version.KeyId, version)))
            : CreateError(HttpStatusCode.NotFound, "KeyNotFound");

    private HttpResponseMessage CreateKey(string name, JsonObject? body)
    {
        if (DeletedKeys.ContainsKey(name))
        {
            return CreateError(HttpStatusCode.Conflict, "ObjectIsDeletedButRecoverable");
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = key.ExportParameters(includePrivateParameters: false).Q;
        var keyId = $"{VaultUri}/keys/{name}/{Guid.NewGuid():N}";
        var version = new KeyVersion
        {
            KeyId = keyId,
            CreatedWhen = CreatedWhen,
            PublicKey = new JsonObject
            {
                ["kid"] = keyId,
                ["kty"] = body?["kty"]?.DeepClone(),
                ["key_ops"] = body?["key_ops"]?.DeepClone(),
                ["crv"] = body?["crv"]?.DeepClone(),
                ["x"] = EncodeCoordinate(publicKey.X),
                ["y"] = EncodeCoordinate(publicKey.Y),
            },
            Tags = body?["tags"]?.DeepClone(),
        };

        if (!Keys.TryGetValue(name, out var versions))
        {
            versions = [];
            Keys.Add(name, versions);
        }

        versions.Add(version);
        return CreateBundle(version);
    }

    private HttpResponseMessage GetVersion(string name, string id) =>
        TryGetVersion(name, id, out var version)
            ? CreateBundle(version)
            : CreateError(HttpStatusCode.NotFound, "KeyNotFound");

    private HttpResponseMessage UpdateVersion(string name, string id, JsonObject? body)
    {
        if (!TryGetVersion(name, id, out var version))
        {
            return CreateError(HttpStatusCode.NotFound, "KeyNotFound");
        }

        version.Enabled = body?["attributes"]?["enabled"]?.GetValue<bool>() ?? version.Enabled;
        version.Tags = body?["tags"]?.DeepClone() ?? version.Tags;
        return CreateBundle(version);
    }

    private HttpResponseMessage DeleteKey(string name)
    {
        if (RefusesDeletion)
        {
            return CreateError(HttpStatusCode.Forbidden, "Forbidden");
        }

        if (!Keys.Remove(name, out var versions))
        {
            return CreateError(HttpStatusCode.NotFound, "KeyNotFound");
        }

        DeletedKeys.Add(name, versions);
        return CreateBundle(versions[^1]);
    }

    private bool TryGetVersion(string name, string id, [NotNullWhen(true)] out KeyVersion? version)
    {
        version = Keys.GetValueOrDefault(name)
            ?.Find(candidate => candidate.KeyId == $"{VaultUri}/keys/{name}/{id}");
        return version is not null;
    }

    private static JsonObject CreateItem(string keyId, KeyVersion version) =>
        new()
        {
            ["kid"] = keyId,
            ["attributes"] = CreateAttributes(version),
            ["tags"] = version.Tags?.DeepClone(),
        };

    private static JsonObject CreateAttributes(KeyVersion version) =>
        new()
        {
            ["enabled"] = version.Enabled,
            ["created"] = version.CreatedWhen.ToUnixTimeSeconds(),
            ["updated"] = version.CreatedWhen.ToUnixTimeSeconds(),
            ["recoveryLevel"] = "Recoverable+Purgeable",
        };

    private static HttpResponseMessage CreateBundle(KeyVersion version) =>
        CreateResponse(
            HttpStatusCode.OK,
            new JsonObject
            {
                ["key"] = version.PublicKey.DeepClone(),
                ["attributes"] = CreateAttributes(version),
                ["tags"] = version.Tags?.DeepClone(),
            }
        );

    private static HttpResponseMessage CreateList(IEnumerable<JsonObject> items) =>
        CreateResponse(
            HttpStatusCode.OK,
            new JsonObject { ["value"] = new JsonArray([.. items]), ["nextLink"] = null }
        );

    private static HttpResponseMessage CreateError(HttpStatusCode statusCode, string code) =>
        CreateResponse(
            statusCode,
            new JsonObject
            {
                ["error"] = new JsonObject { ["code"] = code, ["message"] = code },
            }
        );

    private static HttpResponseMessage CreateResponse(
        HttpStatusCode statusCode,
        JsonObject content
    ) => new(statusCode) { Content = JsonContent.Create(content) };

    private static string EncodeCoordinate(byte[]? coordinate) =>
        BinaryTextEncoding.EncodeToString(coordinate, BinaryTextFormat.Base64UrlStrict);

    /// <summary>
    /// A version of a key.
    /// </summary>
    private sealed class KeyVersion
    {
        public required string KeyId { get; init; }

        public required DateTimeOffset CreatedWhen { get; init; }

        public required JsonObject PublicKey { get; init; }

        public JsonNode? Tags { get; set; }

        public bool Enabled { get; set; } = true;
    }
}
