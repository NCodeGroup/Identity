// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The content of the page that sets a pending second factor up.
/// </summary>
/// <param name="Kind">The kind of the second factor, which the form posts.</param>
/// <param name="KindName">The name of the kind in the language of the page, which titles the page and is the name the
/// form suggests.</param>
/// <param name="FlowId">The handle of the pending enrollment, which the form posts.</param>
/// <param name="MaxNameLength">The number of characters the name of the second factor has at most.</param>
/// <param name="Setup">What the end user sets the second factor up with. The caller owns it.</param>
/// <param name="FormAction">The path the form posts to, relative to the surface the page's base names. Only the
/// security page's own path links back to the security page.</param>
internal sealed record InteractiveSecurityEnrollView(
    string Kind,
    string KindName,
    string FlowId,
    int MaxNameLength,
    InteractiveSecondFactorSetup Setup,
    string FormAction = InteractiveAuthenticationPageRenderer.SecurityEnrollFormAction
);
