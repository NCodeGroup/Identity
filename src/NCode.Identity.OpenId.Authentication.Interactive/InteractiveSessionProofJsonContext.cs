// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The source-generated JSON context for the recent proof of a session.
/// </summary>
// See ADR-1566.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(InteractiveSessionProof))]
internal sealed partial class InteractiveSessionProofJsonContext : JsonSerializerContext;
