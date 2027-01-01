// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// A second factor the security page lists: the credential and the name of its kind in the language of the page.
/// </summary>
/// <param name="Credential">The credential.</param>
/// <param name="KindName">The name of its kind.</param>
internal sealed record InteractiveSecurityFactor(
    InteractiveSecondFactorCredential Credential,
    string KindName
);
