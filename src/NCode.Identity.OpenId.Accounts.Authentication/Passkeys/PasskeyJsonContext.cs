// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Accounts.Authentication.Passkeys;

/// <summary>
/// The source-generated JSON context for the data of a passkey credential.
/// </summary>
// See ADR-1568.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(PasskeyCredentialData))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class PasskeyJsonContext : JsonSerializerContext;
