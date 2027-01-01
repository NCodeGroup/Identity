// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// What an <c>oidc</c> connection keeps between the start of a sign-in and its callback: the nonce the ID token must
/// echo, the PKCE verifier for the token request, the <c>max_age</c> the request sent and when the sign-in started.
/// </summary>
/// <param name="Nonce">The nonce sent in the authorization request.</param>
/// <param name="CodeVerifier">The PKCE code verifier whose <c>S256</c> challenge the request carried.</param>
/// <param name="MaxAgeSeconds">The <c>max_age</c> the request sent in whole seconds, or <see langword="null"/>.</param>
/// <param name="StartedAt">The Unix time in seconds when the sign-in started.</param>
// See ADR-1562.
internal sealed record OpenIdConnectKeptState(
    string Nonce,
    string CodeVerifier,
    long? MaxAgeSeconds,
    long StartedAt
);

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
