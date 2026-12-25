// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Management.ControlPlane;
using NCode.Jose;
using NCode.Jose.Algorithms;
using NCode.Jose.DPoP;
using NCode.Jose.Json;
using NCode.Jwt;
using NCode.Secrets.Collections;

namespace NCode.Identity.OpenId.GlobalDirectory.ControlPlane;

/// <summary>
/// Validates a DPoP-bound access token for the management audience against the management keys that the cell holds in
/// its replica, so a cell that is not the control plane authenticates a caller without a local lookup and without
/// calling the control plane. The token is verified with the replicated keys, never through a discovery document or key
/// set. A token must be sent under the DPoP scheme, must be bound to a key by <c>cnf.jkt</c> and must come with one
/// DPoP proof for the request, made with that key, whose <c>jti</c> has not been used before (RFC 9449): the first use
/// creates a record in the <see cref="IRecordService"/> that lives as long as the proof is accepted. The principal is
/// built from the token's claims. A replica that holds no key answers unavailable, and nothing else does.
/// </summary>
internal sealed class ReplicatedManagementTokenValidator(
    IIssuerAccessTokenValidator accessTokenValidator,
    IControlPlaneReplica replica,
    ISecretKeyCollectionFactory keyCollectionFactory,
    IDPoPProofService proofService,
    IRecordService recordService,
    IOptions<CoordinationHostOptions> hostOptions,
    IOptions<CellOptions> cellOptions,
    TimeProvider timeProvider
) : IManagementTokenValidator
{
    private const string AuthenticationType = "ControlPlaneDPoP";

    /// <summary>
    /// The kind of record that the management DPoP replay keys hold.
    /// </summary>
    private const string ReplayPurpose = "management_dpop_jti";

    /// <summary>
    /// The segment after the host's keyspace that holds the control plane's records.
    /// </summary>
    internal const string KeyspaceSegment = "control-plane";

    private const int ProofLifetimeSeconds = 60;

    private static TimeSpan ProofLifetime { get; } = TimeSpan.FromSeconds(ProofLifetimeSeconds);

    private static string[] AllowedAlgorithms { get; } =
    [
        AlgorithmNames.DigitalSignature.EcdsaSha256,
        AlgorithmNames.DigitalSignature.EcdsaSha384,
        AlgorithmNames.DigitalSignature.EcdsaSha512,
        AlgorithmNames.DigitalSignature.RsaSsaPssSha256,
        AlgorithmNames.DigitalSignature.RsaSsaPssSha384,
        AlgorithmNames.DigitalSignature.RsaSsaPssSha512,
        AlgorithmNames.DigitalSignature.EdDsa,
    ];

    /// <summary>
    /// Gets the thumbprint of the key that an access token confirms.
    /// </summary>
    /// <param name="payload">The payload of the access token.</param>
    /// <returns>The confirmation key thumbprint, or <c>null</c> when the token carries no key binding.</returns>
    private static string? GetConfirmationThumbprint(JsonElement payload)
    {
        if (
            payload.TryGetProperty(JoseClaimNames.Payload.Cnf, out var confirmation)
            && confirmation.ValueKind == JsonValueKind.Object
        )
        {
            return GetString(confirmation, OpenIdProtocol.ConfirmationMethods.JwkThumbprint);
        }

        return null;
    }

    /// <summary>
    /// Creates the principal of a validated access token from its subject, client identifier and scope claims.
    /// </summary>
    /// <param name="payload">The payload of the access token.</param>
    /// <returns>
    /// The <see cref="ClaimsPrincipal"/>, or <c>null</c> when the payload has no subject and no client identifier.
    /// </returns>
    private static ClaimsPrincipal? CreatePrincipal(JsonElement payload)
    {
        var subject = GetString(payload, JoseClaimNames.Payload.Sub);
        var clientId = GetString(payload, JoseClaimNames.Payload.ClientId);
        if (subject is null && clientId is null)
            return null;

        var identity = new ClaimsIdentity(AuthenticationType);

        if (subject is not null)
        {
            var subjectClaim = new Claim(JoseClaimNames.Payload.Sub, subject);
            identity.AddClaim(subjectClaim);
        }

        if (clientId is not null)
        {
            var clientIdClaim = new Claim(JoseClaimNames.Payload.ClientId, clientId);
            identity.AddClaim(clientIdClaim);
        }

        var scope = GetString(payload, JoseClaimNames.Payload.Scope);
        if (scope is not null)
        {
            var scopeClaim = new Claim(JoseClaimNames.Payload.Scope, scope);
            identity.AddClaim(scopeClaim);
        }

        var issuerKindClaim = new Claim(
            ManagementIssuerKinds.ClaimType,
            ManagementIssuerKinds.ControlPlane
        );
        identity.AddClaim(issuerKindClaim);

        return new ClaimsPrincipal(identity);
    }

    /// <summary>
    /// Gets a non-empty string property of a JSON object.
    /// </summary>
    /// <param name="element">The JSON object to read.</param>
    /// <param name="name">The name of the property to read.</param>
    /// <returns>The value, or <c>null</c> when the property is absent, is not a string or is empty.</returns>
    private static string? GetString(JsonElement element, string name) =>
        element.TryGetPropertyValue<string>(name, out var value) && value.Length > 0 ? value : null;

    private IIssuerAccessTokenValidator AccessTokenValidator { get; } = accessTokenValidator;
    private IControlPlaneReplica Replica { get; } = replica;
    private ISecretKeyCollectionFactory KeyCollectionFactory { get; } = keyCollectionFactory;
    private IDPoPProofService ProofService { get; } = proofService;
    private IRecordService RecordService { get; } = recordService;
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;
    private CellOptions CellOptions { get; } = cellOptions.Value;
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public async ValueTask<ManagementTokenValidation> ValidateAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var issuer = CellOptions.ControlPlane.Issuer;
        if (
            string.IsNullOrEmpty(issuer)
            || !ManagementAuthorizationHeader.TryReadToken(
                httpContext,
                OpenIdProtocol.TokenTypes.DPoP,
                out var token
            )
        )
        {
            return ManagementTokenValidation.Unauthenticated;
        }

        var managementKeys = await Replica.GetManagementKeysAsync(cancellationToken);
        if (!managementKeys.HasKeys)
        {
            var retryAfter = TimeSpan.FromSeconds(
                GlobalDirectoryProtocol.UnavailableRetryAfterSeconds
            );
            return ManagementTokenValidation.Unavailable(retryAfter);
        }

        if (
            UnverifiedJwt.TryReadKeyId(token, out var keyId)
            && managementKeys.RevokedKeyIds.Contains(keyId)
        )
            return ManagementTokenValidation.Unauthenticated;

        var signingKeys = KeyCollectionFactory.Create(managementKeys.Keys);
        var validationRequest = new IssuerAccessTokenValidationRequest
        {
            Issuer = issuer,
            Audience = OpenIdConstants.SystemResourceServerIdentifiers.Management,
            Token = token,
            SigningKeys = signingKeys,
        };

        var result = await AccessTokenValidator.ValidateAsync(validationRequest, cancellationToken);
        if (!result.IsValid || result.Payload.ValueKind != JsonValueKind.Object)
            return ManagementTokenValidation.Unauthenticated;

        // A token without a key binding is a bearer token, which a management request never carries.
        var payload = result.Payload;
        var thumbprint = GetConfirmationThumbprint(payload);
        if (
            thumbprint is null
            || !await IsProofValidAsync(httpContext, token, thumbprint, cancellationToken)
        )
        {
            return ManagementTokenValidation.Unauthenticated;
        }

        var principal = CreatePrincipal(payload);
        return principal is null
            ? ManagementTokenValidation.Unauthenticated
            : ManagementTokenValidation.Authenticated(principal);
    }

    /// <summary>
    /// Validates the DPoP proof that accompanies an access token bound to a key: the request carries exactly one proof,
    /// the proof is made for the cell's configured management URL and the request's method and path, it is bound to the
    /// access token and to the key that the token confirms, and it has not been seen within its window.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the request that carries the proof.</param>
    /// <param name="accessToken">The access token that the proof is bound to.</param>
    /// <param name="thumbprint">The thumbprint of the key that the access token confirms.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns><c>true</c> when the proof is valid and accepted for the first time; otherwise, <c>false</c>.</returns>
    private async ValueTask<bool> IsProofValidAsync(
        HttpContext httpContext,
        string accessToken,
        string thumbprint,
        CancellationToken cancellationToken
    )
    {
        var request = httpContext.Request;

        var headers = request.Headers[OpenIdProtocol.DPoP.HeaderName];
        if (headers.Count != 1)
            return false;

        var proofJwt = headers[0];
        if (string.IsNullOrEmpty(proofJwt))
            return false;

        // The URL comes from the cell's configured management URL, never from the request's Host, so a proof made for
        // one cell does not pass in another.
        if (!AbsoluteUri.TryParse(CellOptions.ManagementUrl, out var managementUri))
            return false;

        var parameters = new DPoPProofValidationParameters
        {
            HttpMethod = request.Method,
            HttpUri =
                $"{managementUri.GetLeftPart(UriPartial.Authority)}{request.PathBase}{request.Path}",
            AllowedAlgorithms = AllowedAlgorithms,
            Lifetime = ProofLifetime,
            AccessToken = accessToken,
        };

        var validation = ProofService.ValidateProof(proofJwt, parameters);
        if (validation is not { IsValid: true, Proof: { } proof })
            return false;

        if (!string.Equals(proof.JwkThumbprint, thumbprint, StringComparison.Ordinal))
            return false;

        // A proof is accepted once within its window (RFC 9449 §11.1), which the proof service ends at iat plus the
        // lifetime.
        var now = TimeProvider.GetUtcNow();
        var windowEnd = proof.IssuedAt + ProofLifetime;
        if (!TimeToLive.TryCreateUntil(windowEnd, now, TimeSpan.Zero, out var timeToLive))
            return false;

        var key = CreateReplayKey(proof.JwkThumbprint, proof.Jti);
        var lifetime = RecordLifetime.ForTimeToLive(timeToLive);
        var created = await RecordService.CreateAsync(
            key,
            ReadOnlyMemory<byte>.Empty,
            lifetime,
            options: null,
            cancellationToken
        );
        return created.IsWritten;
    }

    /// <summary>
    /// Creates the key of a proof's replay record: the cell, then a digest of the length-prefixed thumbprint and
    /// <c>jti</c>, so a caller's <c>jti</c> cannot lengthen the key.
    /// </summary>
    /// <param name="thumbprint">The thumbprint of the key that made the proof.</param>
    /// <param name="jti">The proof's identifier.</param>
    /// <returns>The key, in the host's keyspace and its <see cref="KeyspaceSegment"/>.</returns>
    private CoordinationKey CreateReplayKey(string thumbprint, string jti)
    {
        var material = string.Create(
            CultureInfo.InvariantCulture,
            $"{thumbprint.Length}:{thumbprint}{jti}"
        );
        var materialBytes = SecureEncoding.UTF8.GetBytes(material);
        var digest = SHA256.HashData(materialBytes);
        var encodedDigest = BinaryTextEncoding.EncodeToString(
            digest,
            BinaryTextFormat.Base64UrlStrict
        );

        // Built on use, so composing the validator never reads the host options.
        var options = HostOptions.Value;
        var keyspace = new Keyspace(
            options.Cluster,
            [.. options.KeyspaceSegments, KeyspaceSegment]
        );
        return keyspace.CreateKey(ReplayPurpose, CellOptions.Name, encodedDigest);
    }
}
