// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Authentication.Endpoints.Authorization.Messages;
using NCode.Identity.OpenId.Principals;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Describes the token or response whose claims an <see cref="IClaimShaper"/> shapes.
/// </summary>
// See ADR-1570.
[PublicAPI]
public sealed class ClaimShapingEvent
{
    /// <summary>
    /// Gets the delegate that loads the metadata of the subject's principal, which runs at most once and only on
    /// demand.
    /// </summary>
    private Func<CancellationToken, ValueTask<PrincipalMetadata?>> MetadataFactory { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ClaimShapingEvent"/> class.
    /// </summary>
    /// <param name="stage">The stage, from <see cref="ClaimShapingStages"/>.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="clientId">The identifier of the client.</param>
    /// <param name="grantType">The grant type of the request, when there is one.</param>
    /// <param name="effectiveScopes">The scopes that apply to the token or response.</param>
    /// <param name="resources">The resources the token is for.</param>
    /// <param name="requestClaims">The <c>claims</c> request parameter, when there is one.</param>
    /// <param name="subjectId">The subject, when there is one.</param>
    /// <param name="acr">The authentication context class reference, when there is one.</param>
    /// <param name="authenticationMethods">The authentication methods used.</param>
    /// <param name="authTime">The time the subject authenticated, when known.</param>
    /// <param name="identityProvider">The identity provider that authenticated the subject, when known.</param>
    /// <param name="metadataFactory">The delegate that loads the metadata of the subject's principal.</param>
    public ClaimShapingEvent(
        string stage,
        string tenantId,
        string clientId,
        string? grantType,
        IReadOnlyCollection<string> effectiveScopes,
        IReadOnlyCollection<string> resources,
        IRequestClaims? requestClaims,
        string? subjectId,
        string? acr,
        IReadOnlyList<string> authenticationMethods,
        DateTimeOffset? authTime,
        string? identityProvider,
        Func<CancellationToken, ValueTask<PrincipalMetadata?>> metadataFactory
    )
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(clientId);
        ArgumentNullException.ThrowIfNull(effectiveScopes);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(authenticationMethods);
        ArgumentNullException.ThrowIfNull(metadataFactory);

        Stage = stage;
        TenantId = tenantId;
        ClientId = clientId;
        GrantType = grantType;
        EffectiveScopes = effectiveScopes;
        Resources = resources;
        RequestClaims = requestClaims;
        SubjectId = subjectId;
        Acr = acr;
        AuthenticationMethods = authenticationMethods;
        AuthTime = authTime;
        IdentityProvider = identityProvider;
        MetadataFactory = metadataFactory;
    }

    /// <summary>
    /// Gets the stage, from <see cref="ClaimShapingStages"/>.
    /// </summary>
    public string Stage { get; }

    /// <summary>
    /// Gets the identifier of the tenant.
    /// </summary>
    public string TenantId { get; }

    /// <summary>
    /// Gets the identifier of the client.
    /// </summary>
    public string ClientId { get; }

    /// <summary>
    /// Gets the grant type of the request, when there is one.
    /// </summary>
    public string? GrantType { get; }

    /// <summary>
    /// Gets the scopes that apply to the token or response.
    /// </summary>
    public IReadOnlyCollection<string> EffectiveScopes { get; }

    /// <summary>
    /// Gets the resources the token is for.
    /// </summary>
    public IReadOnlyCollection<string> Resources { get; }

    /// <summary>
    /// Gets the <c>claims</c> request parameter, when there is one.
    /// </summary>
    public IRequestClaims? RequestClaims { get; }

    /// <summary>
    /// Gets the subject, when there is one.
    /// </summary>
    public string? SubjectId { get; }

    /// <summary>
    /// Gets the authentication context class reference, when there is one.
    /// </summary>
    public string? Acr { get; }

    /// <summary>
    /// Gets the authentication methods used.
    /// </summary>
    public IReadOnlyList<string> AuthenticationMethods { get; }

    /// <summary>
    /// Gets the time the subject authenticated, when known.
    /// </summary>
    public DateTimeOffset? AuthTime { get; }

    /// <summary>
    /// Gets the identity provider that authenticated the subject, when known.
    /// </summary>
    public string? IdentityProvider { get; }

    /// <summary>
    /// Gets the load that the first call to <see cref="GetMetadataAsync"/> started, which every later call shares.
    /// </summary>
    private Task<PrincipalMetadata?>? MetadataTask { get; set; }

    /// <summary>
    /// Loads the metadata of the subject's principal once and shares it with every later call.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The metadata, or <see langword="null"/> when the event has no subject.</returns>
    public ValueTask<PrincipalMetadata?> GetMetadataAsync(CancellationToken cancellationToken)
    {
        if (SubjectId is null)
            return ValueTask.FromResult<PrincipalMetadata?>(null);

        // The shapers of one event run one after another, so the load needs no lock.
        MetadataTask ??= MetadataFactory(cancellationToken).AsTask();
        return new ValueTask<PrincipalMetadata?>(MetadataTask);
    }
}
