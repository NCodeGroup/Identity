// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// The source-generated JSON context for <see cref="OpenIdConnectKeptState"/>.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(OpenIdConnectKeptState))]
internal sealed partial class OpenIdConnectJsonContext : JsonSerializerContext;
