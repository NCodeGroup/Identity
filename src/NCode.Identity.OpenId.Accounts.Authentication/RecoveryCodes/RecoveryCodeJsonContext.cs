// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;

/// <summary>
/// The source-generated JSON context for the data of a set of recovery codes.
/// </summary>
// See ADR-1567.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(RecoveryCodeData))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class RecoveryCodeJsonContext : JsonSerializerContext;
