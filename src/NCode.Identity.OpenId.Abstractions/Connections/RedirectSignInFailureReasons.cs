// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the reasons a redirect sign-in fails, the vocabulary of its log. The vocabulary is open.
/// </summary>
// See ADR-1562.
[PublicAPI]
public static class RedirectSignInFailureReasons
{
    /// <summary>
    /// The provider answered the authorization request with an error.
    /// </summary>
    public const string ProviderError = "provider_error";

    /// <summary>
    /// The issuer the provider's response names differs from the connection's issuer.
    /// </summary>
    public const string IssuerMismatch = "issuer_mismatch";

    /// <summary>
    /// The provider's response names no issuer although the provider's metadata requires one.
    /// </summary>
    public const string MissingIssuer = "missing_issuer";

    /// <summary>
    /// The provider's response is malformed or incomplete.
    /// </summary>
    public const string InvalidResponse = "invalid_response";

    /// <summary>
    /// The provider's metadata is missing, malformed or unusable.
    /// </summary>
    public const string InvalidMetadata = "invalid_metadata";

    /// <summary>
    /// The provider could not be reached.
    /// </summary>
    public const string ProviderUnavailable = "provider_unavailable";

    /// <summary>
    /// The connection holds no credential to present to the provider.
    /// </summary>
    public const string MissingCredential = "missing_credential";

    /// <summary>
    /// The provider refused the token request.
    /// </summary>
    public const string TokenRequestFailed = "token_request_failed";

    /// <summary>
    /// The ID token the provider issued is invalid.
    /// </summary>
    public const string InvalidIdToken = "invalid_id_token";

    /// <summary>
    /// The user's authentication at the provider is older than the request allows.
    /// </summary>
    public const string AuthenticationTooOld = "authentication_too_old";
}
