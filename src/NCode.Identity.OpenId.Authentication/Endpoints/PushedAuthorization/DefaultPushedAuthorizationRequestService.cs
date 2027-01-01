// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.PushedAuthorization.Grants;
using NCode.Identity.OpenId.Authentication.Endpoints.PushedAuthorization.Results;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Messages;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Settings;
using NCode.Jose.Time;

namespace NCode.Identity.OpenId.Authentication.Endpoints.PushedAuthorization;

/// <summary>
/// Provides a default implementation of <see cref="IPushedAuthorizationRequestService"/> that persists a pushed
/// authorization request as a single-use grant keyed by the opaque reference embedded in the issued <c>request_uri</c>
/// (RFC 9126).
/// </summary>
internal sealed class DefaultPushedAuthorizationRequestService(
    TimeProvider timeProvider,
    ICryptoService cryptoService,
    IPersistedGrantService persistedGrantService,
    ILogger<DefaultPushedAuthorizationRequestService> logger
) : IPushedAuthorizationRequestService
{
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ICryptoService CryptoService { get; } = cryptoService;
    private IPersistedGrantService PersistedGrantService { get; } = persistedGrantService;
    private ILogger<DefaultPushedAuthorizationRequestService> Logger { get; } = logger;

    // Client-authentication secrets are never persisted as part of the pushed request; they authenticate the push
    // itself and are not replayed at the authorization endpoint.
    private static HashSet<string> ExcludedParameters { get; } =
        new(StringComparer.Ordinal)
        {
            OpenIdProtocol.Parameters.ClientSecret,
            OpenIdProtocol.Parameters.ClientAssertion,
            OpenIdProtocol.Parameters.ClientAssertionType,
        };

    /// <inheritdoc />
    public async ValueTask<PushedAuthorizationResult> StoreAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        IRequestValues requestValues,
        CancellationToken cancellationToken
    )
    {
        var tenantId = openIdContext.Tenant.TenantId;
        var settings = openIdClient.Settings;

        var lifetime = settings.GetValue(OpenIdSettingKeys.PushedAuthorizationRequestLifetime);
        var createdWhen = TimeProvider.GetUtcNowWithPrecisionInSeconds();

        var parameters = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (key, value) in requestValues)
        {
            if (ExcludedParameters.Contains(key))
                continue;

            parameters[key] = value.OfType<string>().ToArray();
        }

        var reference = CryptoService.GenerateUrlSafeKey();

        var grant = new PersistedGrant<PushedAuthorizationGrant>
        {
            Status = PersistedGrantStatus.Active,
            TenantId = tenantId,
            ClientId = openIdClient.ClientId,
            SubjectId = null,
            SessionId = null,
            Payload = new PushedAuthorizationGrant
            {
                ClientId = openIdClient.ClientId,
                Parameters = parameters,
            },
        };

        var grantId = PersistedGrantService.CreateGrantId(
            tenantId,
            OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
            reference
        );
        await PersistedGrantService.AddAsync(
            openIdContext,
            grantId,
            grant,
            createdWhen,
            lifetime,
            cancellationToken
        );

        return new PushedAuthorizationResult
        {
            RequestUri = OpenIdProtocol.PushedAuthorizationRequestUriPrefix + reference,
            ExpiresIn = (int)lifetime.TotalSeconds,
        };
    }

    /// <inheritdoc />
    public async ValueTask<IRequestValues> ReadAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string requestUri,
        CancellationToken cancellationToken
    )
    {
        var grantId = GetGrantId(openIdContext, requestUri);

        // The grant is read, not used: the user agent may load the request_uri again until an authorization is issued
        // from it, which revokes it (RFC 9126 §4; FAPI 2.0 Security Profile §5.3.2.2, note 3). See ADR-1089.
        var persistedGrantOrNull =
            await PersistedGrantService.GetOrDefaultAsync<PushedAuthorizationGrant>(
                openIdContext,
                grantId,
                cancellationToken
            );

        // A revoked grant is one an authorization was issued from, which CompleteAsync records.
        if (persistedGrantOrNull is { Status: PersistedGrantStatus.Revoked })
            Logger.PushedAuthorizationRequestReused(
                openIdClient.ClientId,
                openIdContext.Tenant.TenantId
            );

        if (persistedGrantOrNull is not { Status: PersistedGrantStatus.Active } persistedGrant)
            throw InvalidRequestUri(
                openIdContext,
                "The specified 'request_uri' is unknown, expired, or has already been used."
            );

        var payload = persistedGrant.Payload;

        // RFC 9126 §4: a pushed request may only be used by the client that pushed it.
        if (!string.Equals(payload.ClientId, openIdClient.ClientId, StringComparison.Ordinal))
            throw InvalidRequestUri(
                openIdContext,
                "The specified 'request_uri' was not issued to the authenticated client."
            );

        var values = new Dictionary<string, StringValues>(StringComparer.Ordinal);
        foreach (var (key, value) in payload.Parameters)
        {
            var valueArray = value.ToArray();
            values[key] = new StringValues(valueArray);
        }

        return new RequestValuesUsingCollection(
            RequestValuesSourceTypes.PushedAuthorizationRequest,
            values
        );
    }

    /// <inheritdoc />
    public async ValueTask<bool> CompleteAsync(
        OpenIdContext openIdContext,
        string requestUri,
        CancellationToken cancellationToken
    )
    {
        var grantId = GetGrantId(openIdContext, requestUri);

        // Revocation applies whether or not the lifetime has passed, so an end user who signs in after the request_uri
        // expires still completes the authorization the endpoint accepted; only a second authorization is refused.
        var revokedWhen = TimeProvider.GetUtcNowWithPrecisionInSeconds();
        return await PersistedGrantService.SetRevokedOnceAsync(
            openIdContext,
            grantId,
            revokedWhen,
            cancellationToken
        );
    }

    /// <summary>
    /// Gets the identifier of the grant that stores the pushed authorization request a <c>request_uri</c> names.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current request.</param>
    /// <param name="requestUri">The <c>request_uri</c> value supplied to the authorization endpoint.</param>
    /// <returns>The <see cref="PersistedGrantId"/> of the pushed authorization request in the current tenant.</returns>
    /// <exception cref="OpenIdException">Thrown as an <c>invalid_request_uri</c> error when
    /// <paramref name="requestUri"/> does not start with the pushed authorization request prefix or names no reference
    /// after it.</exception>
    private PersistedGrantId GetGrantId(OpenIdContext openIdContext, string requestUri)
    {
        const string prefix = OpenIdProtocol.PushedAuthorizationRequestUriPrefix;
        if (!requestUri.StartsWith(prefix, StringComparison.Ordinal))
            throw InvalidRequestUri(
                openIdContext,
                "The specified 'request_uri' is not a pushed authorization request."
            );

        var reference = requestUri[prefix.Length..];
        if (string.IsNullOrEmpty(reference))
            throw InvalidRequestUri(openIdContext, "The specified 'request_uri' is malformed.");

        return PersistedGrantService.CreateGrantId(
            openIdContext.Tenant.TenantId,
            OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
            reference
        );
    }

    // A failed request_uri lookup cannot be safely redirected to the client (its redirect_uri lives in the request we
    // could not load), so the error is returned directly as an HTTP 400.
    private static OpenIdException InvalidRequestUri(
        OpenIdContext openIdContext,
        string description
    ) =>
        openIdContext
            .ErrorFactory.InvalidRequestUri(description)
            .WithStatusCode(StatusCodes.Status400BadRequest)
            .AsException();
}
