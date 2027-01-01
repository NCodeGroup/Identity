// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Accounts.Authentication.Totp;

/// <summary>
/// The source-generated JSON context for the data of a TOTP credential.
/// </summary>
// See ADR-1567.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(TotpCredentialData))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class TotpJsonContext : JsonSerializerContext;
