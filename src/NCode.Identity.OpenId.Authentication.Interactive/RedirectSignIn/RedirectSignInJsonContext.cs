// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Authentication.Interactive.RedirectSignIn;

/// <summary>
/// The source-generated JSON context for the state of a redirect sign-in.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(RedirectSignInTransaction))]
internal sealed partial class RedirectSignInJsonContext : JsonSerializerContext;
