// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Jose;

namespace NCode.Identity.OpenId.Client.Tokens;

/// <summary>
/// Provides a default implementation of <see cref="IIdTokenValidator"/> that first decrypts an encrypted ID token with
/// the client's keys, then verifies its signature with the provider's signing keys, and then checks its claims with
/// NCode.Jose's ID token profile (OpenID Connect Core §3.1.3.7) and the client's own <c>s_hash</c> and expected-subject
/// checks.
/// </summary>
internal class DefaultIdTokenValidator(
    IProviderMetadataResolver metadataResolver,
    ProviderJwtValidator providerJwtValidator
) : IIdTokenValidator
{
    private IProviderMetadataResolver MetadataResolver { get; } = metadataResolver;
    private ProviderJwtValidator ProviderJwtValidator { get; } = providerJwtValidator;

    /// <inheritdoc />
    public async ValueTask<IdTokenValidationResult> ValidateAsync(
        ClientRegistration registration,
        IdTokenValidationRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(request);

        if (request.Nonce is { Length: 0 })
            throw new ArgumentException("The nonce of the request is empty.", nameof(request));

        if (request.MaxAge < TimeSpan.Zero)
            throw new ArgumentException(
                "The maximum age of the request is negative.",
                nameof(request)
            );

        if (string.IsNullOrEmpty(request.IdToken))
            return Fail(TokenValidationFailureCodes.InvalidToken, "The ID token is empty.");

        var metadata = await MetadataResolver.GetMetadataAsync(
            registration.Authority,
            registration.Transport,
            cancellationToken
        );

        var issuer =
            metadata.Issuer
            ?? throw new OpenIdProviderException(
                "The discovery document of the provider lacks the issuer."
            );

        var jwtProfile = ProviderJwtProfile.ForIdToken(registration, metadata, request);
        var validation = await ProviderJwtValidator.ValidateAsync(
            request.IdToken,
            issuer,
            jwtProfile,
            cancellationToken
        );
        if (!validation.IsValid)
            return Fail(validation.FailureCode, validation.FailureReason);

        // The ID token profile has checked that the 'sub' claim is a non-empty string; the subject that a refreshed ID
        // token must keep is the client's own check (OpenID Connect Core 1.0 §12.2).
        var payload = validation.DecodedJwt.Payload;
        if (request.Subject is { } expectedSubject)
        {
            var subject = payload.GetProperty(JoseClaimNames.Payload.Sub).GetString();
            if (!string.Equals(subject, expectedSubject, StringComparison.Ordinal))
                return Fail(
                    TokenValidationFailureCodes.SubjectMismatch,
                    "The 'sub' claim of the ID token does not match the expected subject."
                );
        }

        var identity = await validation.Result.GetClaimsIdentityAsync(cancellationToken);
        return new IdTokenValidationResult(payload) { Identity = identity };
    }

    private static IdTokenValidationResult Fail(string failureCode, string reason) =>
        new(failureCode, reason);
}
