// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// The members of the client data JSON of Web Authentication §5.8.1 that the verification reads.
/// </summary>
internal readonly record struct WebAuthnClientData
{
    /// <summary>
    /// Gets the ceremony's type, <c>webauthn.create</c> or <c>webauthn.get</c>.
    /// </summary>
    public string Type { get; init; }

    /// <summary>
    /// Gets the base64url encoded challenge.
    /// </summary>
    public string Challenge { get; init; }

    /// <summary>
    /// Gets the origin the browser reports.
    /// </summary>
    public string Origin { get; init; }

    /// <summary>
    /// Gets a value that indicates whether the ceremony ran in a cross-origin frame.
    /// </summary>
    public bool CrossOrigin { get; init; }

    /// <summary>
    /// Gets a value that indicates whether the client data has a <c>topOrigin</c> member.
    /// </summary>
    public bool HasTopOrigin { get; init; }

    /// <summary>
    /// Reads client data.
    /// </summary>
    /// <param name="json">The UTF-8 JSON.</param>
    /// <param name="value">The data read, or the default value when this method returns
    /// <see langword="false"/>.</param>
    /// <returns>
    /// <see langword="false"/> when the JSON is malformed, or a member is missing or has a wrong JSON type.
    /// </returns>
    public static bool TryRead(ReadOnlySpan<byte> json, out WebAuthnClientData value)
    {
        value = default;

        string? type = null;
        string? challenge = null;
        string? origin = null;
        var crossOrigin = false;
        var hasTopOrigin = false;

        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return false;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                if (!reader.Read())
                    return false;

                switch (name)
                {
                    case "type":
                        if (reader.TokenType != JsonTokenType.String)
                            return false;
                        type = reader.GetString();
                        break;

                    case "challenge":
                        if (reader.TokenType != JsonTokenType.String)
                            return false;
                        challenge = reader.GetString();
                        break;

                    case "origin":
                        if (reader.TokenType != JsonTokenType.String)
                            return false;
                        origin = reader.GetString();
                        break;

                    case "crossOrigin":
                        if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
                            return false;
                        crossOrigin = reader.GetBoolean();
                        break;

                    case "topOrigin":
                        if (reader.TokenType != JsonTokenType.String)
                            return false;
                        hasTopOrigin = true;
                        break;

                    default:
                        reader.Skip();
                        break;
                }
            }

            if (reader.TokenType != JsonTokenType.EndObject)
                return false;
        }
        catch (JsonException)
        {
            return false;
        }

        if (type is null || challenge is null || origin is null)
            return false;

        value = new WebAuthnClientData
        {
            Type = type,
            Challenge = challenge,
            Origin = origin,
            CrossOrigin = crossOrigin,
            HasTopOrigin = hasTopOrigin,
        };
        return true;
    }
}
