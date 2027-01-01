// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace NCode.Identity.OpenId.Accounts.Authentication.Enrollments;

/// <summary>
/// The source-generated JSON context for the state of a pending second-factor enrollment.
/// </summary>
// See ADR-1566.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(PendingEnrollmentState))]
internal sealed partial class PendingEnrollmentJsonContext : JsonSerializerContext;
