// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Setup;

/// <summary>
/// Represents a second factor that a recovery removed. The audit names a removed credential by its kind and
/// identifier only.
/// </summary>
/// <param name="Kind">The kind of the removed credential.</param>
/// <param name="CredentialId">The identifier of the removed credential.</param>
internal sealed record RemovedSecondFactor(string Kind, string CredentialId);
