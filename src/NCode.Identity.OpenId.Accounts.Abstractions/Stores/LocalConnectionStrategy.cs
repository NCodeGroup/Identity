// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.Settings;
using NCode.Jose.Json;

namespace NCode.Identity.OpenId.Accounts.Stores;

/// <summary>
/// The <c>local</c> connection strategy: a connection whose end users are the accounts of a named local-account store.
/// </summary>
// See ADR-1535 and ADR-1051.
internal sealed class LocalConnectionStrategy(LocalAccountStoreCatalog catalog)
    : IConnectionStrategy
{
    private const string StoreProperty = "store";

    /// <summary>
    /// The start of every error <see cref="ValidateOptions"/> returns, which names the options member.
    /// </summary>
    private const string ErrorPrefix = StoreProperty + ": ";

    /// <summary>
    /// Reads the store name from a connection's options.
    /// </summary>
    /// <param name="options">The options of a local connection.</param>
    /// <returns>The store name, or <see langword="null"/> when the options name none.</returns>
    private static string? ReadStore(JsonElement options) =>
        options.ValueKind == JsonValueKind.Object
        && options.TryGetPropertyValue<string>(StoreProperty, out var store)
            ? store
            : null;

    /// <inheritdoc/>
    public string Name => ConnectionStrategyNames.Local;

    /// <inheritdoc/>
    public string SignInMethod => ConnectionSignInMethods.Password;

    /// <inheritdoc/>
    public IReadOnlyCollection<string> CredentialOptions => [];

    /// <inheritdoc/>
    public string? IssuerOption => null;

    /// <inheritdoc/>
    public string? ValidateOptions(JsonElement options, IReadOnlySettingCollection tenantSettings)
    {
        if (options.ValueKind != JsonValueKind.Object)
        {
            return ErrorPrefix + "The options of a local connection must be a JSON object.";
        }

        foreach (var property in options.EnumerateObject())
        {
            if (!string.Equals(property.Name, StoreProperty, StringComparison.Ordinal))
            {
                return $"{ErrorPrefix}The options of a local connection have no '{property.Name}' member.";
            }
        }

        if (!options.TryGetPropertyValue<string>(StoreProperty, out var storeName))
        {
            return $"{ErrorPrefix}The options of a local connection must have a string '{StoreProperty}' that names a local-account store.";
        }

        if (!catalog.Contains(storeName))
        {
            return $"{ErrorPrefix}The local-account store '{storeName}' is not registered.";
        }

        return null;
    }

    /// <inheritdoc/>
    public string? ValidateOptionsChange(
        JsonElement current,
        JsonElement proposed,
        bool hasDependents
    )
    {
        // The store holds the connection's accounts, so a different store would leave them unreachable.
        var currentStore = ReadStore(current);
        var proposedStore = ReadStore(proposed);
        return string.Equals(currentStore, proposedStore, StringComparison.Ordinal)
            ? null
            : "The store of a local connection cannot change.";
    }
}
