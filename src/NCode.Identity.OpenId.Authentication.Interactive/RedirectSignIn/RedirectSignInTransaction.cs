// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace NCode.Identity.OpenId.Authentication.Interactive.RedirectSignIn;

/// <summary>
/// The state of a redirect sign-in that waits for its callback: the connection the browser was sent through, where the
/// sign-in continues, the language of the pages, and the state the interactive surface keeps across the redirect.
/// </summary>
/// <param name="ConnectionId">The identifier of the connection the browser was sent through.</param>
/// <param name="ReturnUrl">The local URL the sign-in continues at once it completes.</param>
/// <param name="LanguageTag">The language tag of the pages, when the browser chose one.</param>
/// <param name="KeptState">The state the interactive surface keeps across the redirect.</param>
internal sealed record RedirectSignInTransaction(
    string ConnectionId,
    string ReturnUrl,
    string? LanguageTag,
    JsonElement KeptState
);
