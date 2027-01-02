// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the <c>presented_tokens</c> option of a connection: the uses its provider's tokens count for and the
/// clients that may present them. A connection without the option accepts no presented token.
/// </summary>
// See ADR-1565.
[PublicAPI]
public sealed class PresentedTokenOptions
{
    /// <summary>
    /// The start of every error the parser returns, which names the options member.
    /// </summary>
    private const string ErrorPrefix = "presented_tokens: ";

    /// <summary>
    /// The member that lists the uses a connection accepts a presented token for.
    /// </summary>
    private const string UsesMember = "uses";

    /// <summary>
    /// The member that maps an audience to the clients it entitles.
    /// </summary>
    private const string AudiencesMember = "audiences";

    /// <summary>
    /// Gets the options of a connection that lists no use, which accepts no presented token.
    /// </summary>
    public static PresentedTokenOptions Empty { get; } = CreateEmpty();

    /// <summary>
    /// Creates the options of a connection that lists no use.
    /// </summary>
    /// <returns>The options that accept no presented token.</returns>
    private static PresentedTokenOptions CreateEmpty() =>
        new() { Uses = [], Audiences = FrozenDictionary<string, ImmutableArray<string>>.Empty };

    /// <summary>
    /// Gets the uses a token of the connection's provider counts for, such as the <see cref="PresentedTokenUses"/>
    /// values. Uses are compared ordinally.
    /// </summary>
    public required ImmutableArray<string> Uses { get; init; }

    /// <summary>
    /// Gets, for an audience a provider writes into its tokens, the identifiers of the clients that may present a token
    /// carrying it. An audience without an entry entitles no client.
    /// </summary>
    public required FrozenDictionary<string, ImmutableArray<string>> Audiences { get; init; }

    /// <summary>
    /// Determines whether a use is listed.
    /// </summary>
    /// <param name="use">The use, such as <see cref="PresentedTokenUses.SubjectToken"/>.</param>
    /// <returns><see langword="true"/> when <see cref="Uses"/> lists <paramref name="use"/>.</returns>
    public bool Allows(string use)
    {
        ArgumentNullException.ThrowIfNull(use);
        return Uses.Contains(use, StringComparer.Ordinal);
    }

    /// <summary>
    /// Parses the <c>presented_tokens</c> option of a connection.
    /// </summary>
    /// <param name="element">The value of the option.</param>
    /// <param name="options">The parsed <see cref="PresentedTokenOptions"/> when this method returns
    /// <see langword="true"/>.</param>
    /// <param name="error">Why the value is refused when this method returns <see langword="false"/>. It starts with
    /// <c>presented_tokens: </c>.</param>
    /// <returns>
    /// <see langword="true"/> when the value is an object whose optional <c>uses</c> is a non-empty array of non-empty
    /// strings and whose optional <c>audiences</c> is an object whose every value is a non-empty array of non-empty
    /// client identifiers, and that holds no other member.
    /// </returns>
    public static bool TryParse(
        JsonElement element,
        [NotNullWhen(true)] out PresentedTokenOptions? options,
        [NotNullWhen(false)] out string? error
    )
    {
        options = null;

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = ErrorPrefix + "must be an object.";
            return false;
        }

        var uses = ImmutableArray<string>.Empty;
        var audiences = new Dictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);

        foreach (var property in element.EnumerateObject())
        {
            switch (property.Name)
            {
                case UsesMember:
                    if (!TryReadStrings(property.Value, UsesMember, out uses, out error))
                    {
                        return false;
                    }
                    break;

                case AudiencesMember:
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        error = ErrorPrefix + AudiencesMember + " must be an object.";
                        return false;
                    }

                    foreach (var audience in property.Value.EnumerateObject())
                    {
                        var name = AudiencesMember + "." + audience.Name;
                        if (!TryReadStrings(audience.Value, name, out var clients, out error))
                        {
                            return false;
                        }

                        audiences[audience.Name] = clients;
                    }
                    break;

                default:
                    error = ErrorPrefix + $"'{property.Name}' is not a member.";
                    return false;
            }
        }

        options = new PresentedTokenOptions
        {
            Uses = uses,
            Audiences = audiences.ToFrozenDictionary(StringComparer.Ordinal),
        };
        error = null;
        return true;
    }

    /// <summary>
    /// Reads a member that is a non-empty array of non-empty strings.
    /// </summary>
    /// <param name="element">The value of the member.</param>
    /// <param name="name">The name that an error gives the member.</param>
    /// <param name="values">The strings when this method returns <see langword="true"/>.</param>
    /// <param name="error">Why the value is refused when this method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when the value is a non-empty array of non-empty strings.</returns>
    private static bool TryReadStrings(
        JsonElement element,
        string name,
        out ImmutableArray<string> values,
        [NotNullWhen(false)] out string? error
    )
    {
        values = ImmutableArray<string>.Empty;

        if (element.ValueKind != JsonValueKind.Array)
        {
            error = ErrorPrefix + $"{name} must be an array.";
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (var item in element.EnumerateArray())
        {
            var value = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrEmpty(value))
            {
                error = ErrorPrefix + $"{name} must list non-empty strings.";
                return false;
            }

            builder.Add(value);
        }

        if (builder.Count == 0)
        {
            error = ErrorPrefix + $"{name} must not be empty.";
            return false;
        }

        values = builder.ToImmutable();
        error = null;
        return true;
    }
}
