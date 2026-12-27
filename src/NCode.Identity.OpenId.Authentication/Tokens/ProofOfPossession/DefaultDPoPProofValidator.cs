// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Settings;
using NCode.Jose.DPoP;

namespace NCode.Identity.OpenId.Authentication.Tokens.ProofOfPossession;

/// <summary>
/// Provides the default implementation of the <see cref="IDPoPProofValidator"/> abstraction (RFC 9449 §4.3). The checks
/// — structure, signature, HTTP binding, freshness, access-token hash, server nonce, key binding and replay — are the
/// JOSE <see cref="IDPoPRequestValidator"/> building block's, partitioned by tenant; this validator supplies the
/// client's DPoP settings and maps a rejection to <c>invalid_dpop_proof</c> or the <c>use_dpop_nonce</c> challenge
/// before returning the RFC 7638 JWK thumbprint of the proof key.
/// </summary>
internal class DefaultDPoPProofValidator(IDPoPRequestValidator requestValidator)
    : IDPoPProofValidator
{
    private IDPoPRequestValidator RequestValidator { get; } = requestValidator;

    /// <inheritdoc />
    public async ValueTask<string> ValidateAsync(
        OpenIdContext openIdContext,
        DPoPProofValidationRequest request,
        CancellationToken cancellationToken
    )
    {
        var errorFactory = openIdContext.ErrorFactory;
        var settings = request.Settings;
        var lifetime = settings.GetValue(OpenIdSettingKeys.DPoPProofLifetime);

        var proofParameters = new DPoPProofValidationParameters
        {
            HttpMethod = request.HttpMethod,
            HttpUri = request.HttpUri,
            AllowedAlgorithms = settings.GetValue(OpenIdSettingKeys.DPoPSigningAlgValuesSupported),
            Lifetime = lifetime,
            AccessToken = request.AccessToken,
        };

        // When the server requires a nonce, the proof must carry a valid one; otherwise the client is challenged with a
        // fresh nonce (RFC 9449 §8).
        var parameters = new DPoPRequestValidationParameters
        {
            Proof = proofParameters,
            RequireNonce = settings.GetValue(OpenIdSettingKeys.DPoPNonceRequired),
            Partition = openIdContext.Tenant.TenantId,
            ExpectedJwkThumbprint = request.ExpectedJwkThumbprint,
        };

        var result = await RequestValidator.ValidateAsync(
            request.ProofJwt,
            parameters,
            cancellationToken
        );

        if (result is not { IsValid: true, Proof: { } proof })
        {
            if (result.FailureCode == DPoPValidationFailureCodes.UseNonce)
            {
                openIdContext.Http.Response.Headers[OpenIdProtocol.DPoP.NonceHeaderName] =
                    result.Nonce;

                throw errorFactory
                    .Create(OpenIdProtocol.ErrorCodes.UseDPoPNonce)
                    .WithDescription("The DPoP proof requires a server-provided nonce.")
                    .WithStatusCode(StatusCodes.Status400BadRequest)
                    .AsException();
            }

            throw errorFactory
                .Create(OpenIdProtocol.ErrorCodes.InvalidDPoPProof)
                .WithDescription(result.FailureReason)
                .WithStatusCode(StatusCodes.Status400BadRequest)
                .AsException();
        }

        if (!string.IsNullOrEmpty(result.Nonce))
        {
            openIdContext.Http.Response.Headers[OpenIdProtocol.DPoP.NonceHeaderName] = result.Nonce;
        }

        return proof.JwkThumbprint;
    }
}
