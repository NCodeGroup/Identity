// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// An <see cref="IConnectionStrategy"/> that stands for one that signs users in through an upstream provider: it
/// presents a credential, which belongs to the <c>issuer</c> and the <c>client_id</c> of its options.
/// </summary>
public sealed class UpstreamConnectionStrategy : IConnectionStrategy
{
    /// <summary>
    /// The name of the strategy.
    /// </summary>
    public const string StrategyName = "upstream";

    private static HashSet<string> KnownMembers { get; } =
        new(StringComparer.Ordinal) { "issuer", "client_id", "scopes" };

    /// <inheritdoc />
    public string Name => StrategyName;

    /// <inheritdoc />
    public string SignInMethod => "test_upstream";

    /// <inheritdoc />
    public IReadOnlyCollection<string> CredentialOptions { get; } = ["issuer", "client_id"];

    /// <inheritdoc />
    public string? IssuerOption => "issuer";

    /// <inheritdoc />
    public string? ValidateOptions(JsonElement options, IReadOnlySettingCollection tenantSettings)
    {
        var unknown = options
            .EnumerateObject()
            .Select(property => property.Name)
            .FirstOrDefault(name => !KnownMembers.Contains(name));
        return unknown is null ? null : $"The options member '{unknown}' is unknown.";
    }

    /// <inheritdoc />
    public string? ValidateOptionsChange(
        JsonElement current,
        JsonElement proposed,
        bool hasDependents
    ) => null;
}
