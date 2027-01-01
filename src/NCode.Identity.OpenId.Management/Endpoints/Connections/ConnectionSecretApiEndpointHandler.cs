// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using NCode.Buffers;
using NCode.Identity.AspNetCore;
using NCode.Identity.Cryptography;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Management.Auditing;
using NCode.Identity.OpenId.Management.Authorization;
using NCode.Identity.OpenId.Management.Contracts.Connections;
using NCode.Identity.OpenId.Management.Contracts.Secrets;
using NCode.Identity.OpenId.Management.Endpoints.Secrets;
using NCode.Identity.OpenId.Management.Logging;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Registration.AspNetCore;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Secrets.Persistence.Protection;
using NCode.Secrets.Keys;
using NCode.Secrets.KeyTypes;

namespace NCode.Identity.OpenId.Management.Endpoints.Connections;

/*

GET    api/tenants/{tenantId}/connections/{connectionId}/secrets
POST   api/tenants/{tenantId}/connections/{connectionId}/secrets
POST   api/tenants/{tenantId}/connections/{connectionId}/secrets/shared
GET    api/tenants/{tenantId}/connections/{connectionId}/secrets/{secretId}
GET    api/tenants/{tenantId}/connections/{connectionId}/secrets/{secretId}/public-key
POST   api/tenants/{tenantId}/connections/{connectionId}/secrets/{secretId}/rotate
PUT    api/tenants/{tenantId}/connections/{connectionId}/secrets/{secretId}
DELETE api/tenants/{tenantId}/connections/{connectionId}/secrets/{secretId}

*/

/// <summary>
/// Provides the API endpoints for managing the credentials a connection presents to its upstream provider: a shared
/// secret the provider issued and a key pair the server generated. No endpoint returns a value, not even once: the
/// caller supplied the shared secret, and the private key never leaves the server.
/// </summary>
// See ADR-1563.
internal class ConnectionSecretApiEndpointHandler(
    IStoreManagerFactory storeManagerFactory,
    IAuthorizationService authorizationService,
    IConnectionStrategyCatalog strategyCatalog,
    ISecretValidator secretValidator,
    ISecretKeyTypeCatalog secretKeyTypeCatalog,
    ISecretGenerator secretGenerator,
    ISecretSerializer secretSerializer,
    ISecretPublicKeyConverter secretPublicKeyConverter,
    ISecretProtectorProvider secretProtectorProvider,
    TimeProvider timeProvider,
    ICryptoService cryptoService,
    IManagementAuditRecorder managementAuditRecorder,
    ILogger<ConnectionSecretApiEndpointHandler> logger
) : BaseApiEndpointHandler, IEndpointProvider
{
    /// <summary>
    /// Contains the detail of the <c>400 Bad Request</c> answer to a key pair without a use or an algorithm.
    /// </summary>
    private const string KeyPairNamesItsUseDetail =
        "A connection's key pair must name its use and its algorithm.";

    /// <summary>
    /// Contains the detail of the <c>400 Bad Request</c> answer to a change of a shared secret that names more than its
    /// expiry.
    /// </summary>
    private const string SharedSecretHasItsExpiryAloneDetail =
        "A connection's shared secret takes no use, algorithm, activation or retirement: its expiry alone changes.";

    /// <summary>
    /// Creates the <c>400 Bad Request</c> response with the specified detail.
    /// </summary>
    /// <param name="detail">The explanation the caller reads, which never quotes a value.</param>
    /// <returns>The response.</returns>
    private static IResult BadRequest(string detail) =>
        TypedResults.Problem(detail: detail, statusCode: StatusCodes.Status400BadRequest);

    /// <summary>
    /// Has the response dispose a supplied value, which zeroes it when the request ends, whatever the endpoint answers.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="value">The supplied value, if the request has one.</param>
    private static void DisposeWithResponse(HttpContext httpContext, Secret<char>? value)
    {
        if (value is not null)
        {
            httpContext.Response.RegisterForDispose(value);
        }
    }

    /// <summary>
    /// Finds a secret of a connection by its identifier, which identifiers compare without regard to case.
    /// </summary>
    /// <param name="connection">The connection that holds the secret.</param>
    /// <param name="secretId">The identifier of the secret.</param>
    /// <returns>The secret, or <see langword="null"/> when the connection holds none with the identifier.</returns>
    private static PersistedSecret? FindSecretOrDefault(
        PersistedConnection connection,
        string secretId
    ) =>
        connection.Secrets.Value.FirstOrDefault(secret =>
            string.Equals(secret.SecretId, secretId, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>
    /// Gets the factory of the unit of work that each endpoint reads and writes in.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the registered strategies, which say whether a connection presents a credential.
    /// </summary>
    private IConnectionStrategyCatalog StrategyCatalog { get; } = strategyCatalog;

    /// <summary>
    /// Gets the validator of a supplied value and of the metadata a request gives a secret.
    /// </summary>
    private ISecretValidator SecretValidator { get; } = secretValidator;

    /// <summary>
    /// Gets the registered key types, which say whether a type generates a key pair.
    /// </summary>
    private ISecretKeyTypeCatalog SecretKeyTypeCatalog { get; } = secretKeyTypeCatalog;

    /// <summary>
    /// Gets the generator of a key pair, which also imports a shared secret the provider issued.
    /// </summary>
    private ISecretGenerator SecretGenerator { get; } = secretGenerator;

    /// <summary>
    /// Gets the serializer that reads the public half of a stored key pair.
    /// </summary>
    private ISecretSerializer SecretSerializer { get; } = secretSerializer;

    /// <summary>
    /// Gets the converter that answers the public half of a stored key pair.
    /// </summary>
    private ISecretPublicKeyConverter SecretPublicKeyConverter { get; } = secretPublicKeyConverter;

    /// <summary>
    /// Gets the provider of the protector that seals a secret under the tenant's master key.
    /// </summary>
    private ISecretProtectorProvider SecretProtectorProvider { get; } = secretProtectorProvider;

    /// <summary>
    /// Gets the clock that a secret's instants are judged by.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the recorder of the audit event of each change.
    /// </summary>
    private IManagementAuditRecorder ManagementAuditRecorder { get; } = managementAuditRecorder;

    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger Logger { get; } = logger;

    /// <inheritdoc />
    protected override IAuthorizationService AuthorizationService { get; } = authorizationService;

    /// <inheritdoc />
    protected override ICryptoService CryptoService { get; } = cryptoService;

    /// <inheritdoc />
    public void Map(IEndpointRouteBuilder endpoints)
    {
        // No cache keeps an answer about a credential, although none carries a value (ADR-1563). The root management
        // group marks every route's bodies as confidential, so HTTP logging never writes a supplied value (ADR-1503).
        var secrets = endpoints
            .MapGroup("/connections/{connectionId}/secrets")
            .WithTags(OpenIdConstants.EndpointTags.Connections)
            .WithNoStore();

        secrets
            .MapGet("", GetSecretsAsync)
            .Produces<ConnectionSecretsResource>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        secrets
            .MapPost("", CreateSecretAsync)
            .Produces<SecretResource>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
        secrets
            .MapPost("/shared", CreateSharedSecretAsync)
            .Produces<SecretResource>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
        secrets
            .MapGet("/{secretId}", GetSecretAsync)
            .Produces<SecretResource>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        secrets
            .MapGet("/{secretId}/public-key", GetPublicKeyAsync)
            .Produces<PublicKeyResource>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        secrets
            .MapPost("/{secretId}/rotate", RotateSecretAsync)
            .Produces<SecretResource>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
        secrets
            .MapPut("/{secretId}", UpdateSecretAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
        secrets
            .MapDelete("/{secretId}", DeleteSecretAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);
    }

    /// <summary>
    /// Maps a <see cref="PersistedConnectionSecrets"/> to its <see cref="ConnectionSecretsResource"/> representation.
    /// </summary>
    /// <param name="secrets">The <see cref="PersistedConnectionSecrets"/> to map.</param>
    /// <returns>The mapped <see cref="ConnectionSecretsResource"/>.</returns>
    internal virtual ConnectionSecretsResource ToConnectionSecretsResource(
        PersistedConnectionSecrets secrets
    ) =>
        new()
        {
            TenantId = secrets.TenantId,
            ConnectionId = secrets.ConnectionId,
            ConcurrencyToken = secrets.ConcurrencyToken,
            Secrets = ToSecretsResource(secrets.Value),
        };

    /// <summary>
    /// Gets the <c>409 Conflict</c> answer for a connection whose strategy presents no credential, such as
    /// <c>local</c>, or whose strategy is not registered, so nothing would present one; or <c>null</c> when the
    /// connection can hold credentials.
    /// </summary>
    /// <param name="connection">The connection to check.</param>
    /// <returns>The refusal, or <c>null</c>.</returns>
    internal virtual IResult? GetCredentialRefusalOrDefault(PersistedConnection connection)
    {
        if (
            StrategyCatalog.TryGetStrategy(connection.Strategy, out var strategy)
            && strategy.CredentialOptions.Count > 0
        )
        {
            return null;
        }

        return TypedResults.Problem(
            detail: "The connection's strategy presents no credential or is not registered.",
            statusCode: StatusCodes.Status409Conflict
        );
    }

    /// <summary>
    /// Gets the reason that a request to generate a key pair does not describe one a connection can use, or <c>null</c>
    /// when it does. The key pair names its use, which says whether it signs or decrypts, and its algorithm; and it
    /// never rolls over by itself, because the provider has to know the new public half first.
    /// </summary>
    /// <param name="request">The request, which <see cref="ISecretValidator.ValidateCreate"/> accepted.</param>
    /// <returns>The reason, or <c>null</c>.</returns>
    private string? GetKeyPairErrorOrDefault(CreateSecretRequest request)
    {
        if (
            !SecretKeyTypeCatalog.TryGet(request.SecretType, out var descriptor)
            || !descriptor.IsAsymmetric
            || !descriptor.SupportsPublicKeyExport
        )
        {
            return "A connection generates key pairs alone; store a shared secret that the provider issued at 'secrets/shared'.";
        }

        if (request.Use is null || request.Algorithm is null)
        {
            return KeyPairNamesItsUseDetail;
        }

        return request.AutomaticRollover
            ? "A connection's key pair cannot roll over by itself, because the provider must know the new public key first; rotate it instead."
            : null;
    }

    /// <summary>
    /// Gets the metadata of a secret as an audit event records it, never its value.
    /// </summary>
    /// <param name="secret">The secret that changed.</param>
    /// <returns>The metadata.</returns>
    private JsonElement? ToSecretValues(PersistedSecret secret)
    {
        var secretResource = ToSecretResource(secret);
        return ToResourceValues(secretResource);
    }

    /// <summary>
    /// Creates the <c>201 Created</c> response of a stored secret, whose body is its metadata.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="connection">The connection that holds the secret.</param>
    /// <param name="secret">The stored secret.</param>
    /// <returns>The response.</returns>
    private IResult ToCreatedResult(
        HttpContext httpContext,
        PersistedConnection connection,
        PersistedSecret secret
    )
    {
        httpContext.Response.Headers.ETag = ManagementEntityTags.Format(secret.ConcurrencyToken);
        var location =
            $"/tenants/{connection.TenantId}/connections/{connection.ConnectionId}/secrets/{secret.SecretId}";
        var secretResource = ToSecretResource(secret);
        return TypedResults.Created(location, secretResource);
    }

    /// <summary>
    /// Creates the secret that stores a shared secret the provider issued, protected under the tenant's master key.
    /// </summary>
    /// <param name="connection">The connection that will hold the secret.</param>
    /// <param name="value">The value the caller supplied, or <c>null</c> when the request has none.</param>
    /// <param name="expiresWhen">The instant the secret expires.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The secret, or the refusal of the request.</returns>
    private async ValueTask<ConnectionSecretCreation> BuildSharedSecretAsync(
        PersistedConnection connection,
        Secret<char>? value,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    )
    {
        if (value is null)
        {
            var valueRefusal = BadRequest(
                "The request must supply the value of the shared secret that the provider issued."
            );
            return ConnectionSecretCreation.Refused(valueRefusal);
        }

        var createdWhen = TimeProvider.GetUtcNow();
        var error = SecretValidator.ValidateSharedSecret(value, createdWhen, expiresWhen);
        if (error is not null)
        {
            var refusal = ToErrorResult(error);
            return ConnectionSecretCreation.Refused(refusal);
        }

        var secretId = CryptoService.GenerateResourceId();
        var conflict = SecretIdConflictOrDefault(connection.Secrets.Value, secretId);
        if (conflict is not null)
        {
            return ConnectionSecretCreation.Refused(conflict);
        }

        var owner = SecretOwner.ForTenant(connection.TenantId);
        var protector = await SecretProtectorProvider.GetProtectorAsync(
            owner,
            [],
            cancellationToken
        );
        var request = new SharedSecretRequest
        {
            SecretId = secretId,
            CreatedWhen = createdWhen,
            ExpiresWhen = expiresWhen,
        };
        var secret = SecretGenerator.ImportReversibleSharedSecret(protector, request, value);
        return ConnectionSecretCreation.Created(secret);
    }

    /// <summary>
    /// Creates the secret that stores a key pair the server generates, protected under the tenant's master key.
    /// </summary>
    /// <param name="connection">The connection that will hold the key pair.</param>
    /// <param name="request">The request that describes the key pair.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The secret, or the refusal of the request.</returns>
    private async ValueTask<ConnectionSecretCreation> BuildKeyPairAsync(
        PersistedConnection connection,
        CreateSecretRequest request,
        CancellationToken cancellationToken
    )
    {
        var createdWhen = TimeProvider.GetUtcNow();
        var validation = SecretValidator.ValidateCreate(request, createdWhen);
        if (!validation.IsValid)
        {
            var invalid = ToErrorResult(validation.Error);
            return ConnectionSecretCreation.Refused(invalid);
        }

        var keyPairError = GetKeyPairErrorOrDefault(request);
        if (keyPairError is not null)
        {
            var refusal = BadRequest(keyPairError);
            return ConnectionSecretCreation.Refused(refusal);
        }

        var secretId = CryptoService.GenerateResourceId();
        var conflict = SecretIdConflictOrDefault(connection.Secrets.Value, secretId);
        if (conflict is not null)
        {
            return ConnectionSecretCreation.Refused(conflict);
        }

        var owner = SecretOwner.ForTenant(connection.TenantId);
        var protector = await SecretProtectorProvider.GetProtectorAsync(
            owner,
            [],
            cancellationToken
        );
        var generateRequest = new GenerateSecretRequest
        {
            SecretId = secretId,
            SecretType = request.SecretType,
            GenerationParameters = validation.GenerationParameters,
            Use = request.Use,
            Algorithm = request.Algorithm,
            CreatedWhen = createdWhen,
            ActivatesWhen = request.ActivatesWhen,
            RetiresWhen = request.RetiresWhen,
            ExpiresWhen = request.ExpiresWhen,
        };
        try
        {
            // A generated key pair reveals no material. Disposing the result at once zeroes what a key type of another
            // package reveals all the same, because no response of a connection carries it.
            using var generated = SecretGenerator.GenerateSecret(protector, generateRequest);
            return ConnectionSecretCreation.Created(generated.Secret);
        }
        catch (Exception exception)
            when (exception is ArgumentException or InvalidOperationException)
        {
            Logger.SecretGenerationFailed(exception);
            var refusal = BadRequest(
                "The key pair could not be generated from the supplied parameters."
            );
            return ConnectionSecretCreation.Refused(refusal);
        }
    }

    /// <summary>
    /// Creates the replacement of a rotated credential: the shared secret the request supplies, or a key pair like the
    /// rotated one that the server generates.
    /// </summary>
    /// <param name="connection">The connection that holds the credential.</param>
    /// <param name="secret">The rotated credential.</param>
    /// <param name="request">The request that describes the rotation.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The replacement, or the refusal of the request.</returns>
    private async ValueTask<ConnectionSecretCreation> BuildReplacementAsync(
        PersistedConnection connection,
        PersistedSecret secret,
        RotateConnectionSecretRequest request,
        CancellationToken cancellationToken
    )
    {
        if (string.Equals(secret.SecretType, SecretTypes.Symmetric, StringComparison.Ordinal))
        {
            if (request.ActivatesWhen is not null)
            {
                var activationRefusal = BadRequest(
                    "A shared secret has no activation of its own: it is presented as soon as it is stored."
                );
                return ConnectionSecretCreation.Refused(activationRefusal);
            }

            return await BuildSharedSecretAsync(
                connection,
                request.Value,
                request.ExpiresWhen,
                cancellationToken
            );
        }

        if (request.Value is not null)
        {
            var valueRefusal = BadRequest(
                "The replacement of a key pair is generated by the server, so the request names no value."
            );
            return ConnectionSecretCreation.Refused(valueRefusal);
        }

        if (request.ActivatesWhen is not { } activatesWhen)
        {
            var instantRefusal = BadRequest(
                "The rotation of a key pair must name when its replacement activates, so that its public key can be registered at the provider first."
            );
            return ConnectionSecretCreation.Refused(instantRefusal);
        }

        // The curve is read from the stored public half, because a size alone does not name it (ADR-1268).
        var publicKey = SecretSerializer.DeserializePublicSecret(secret);
        var createRequest = new CreateSecretRequest
        {
            SecretType = secret.SecretType,
            KeySizeBits = secret.KeySizeBits,
            Curve = (publicKey as AsymmetricSecretKey)?.CurveName,
            Use = secret.Use,
            Algorithm = secret.Algorithm,
            ExpiresWhen = request.ExpiresWhen,
            ActivatesWhen = activatesWhen,
        };
        return await BuildKeyPairAsync(connection, createRequest, cancellationToken);
    }

    /// <summary>
    /// Gets the metadata of the credentials that a connection holds.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="tenantId">The identifier of the OpenID Tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="200">The connection's credentials, without their values.</response>
    /// <response code="404">The connection does not exist.</response>
    [EndpointName("api/connections/secrets/get")]
    internal virtual async ValueTask<IResult> GetSecretsAsync(
        HttpContext httpContext,
        [FromRoute] string tenantId,
        [FromRoute] string connectionId,
        CancellationToken cancellationToken
    )
    {
        var tenantScope = TenantScopeResource.For(tenantId);
        return await ProcessGetAsync(
            httpContext,
            tenantScope,
            Operations.Read,
            async token =>
            {
                await using var storeManager = await StoreManagerFactory.CreateAsync(token);
                var store = storeManager.GetStore<IConnectionStore>();
                return await store.GetSecretsOrDefaultAsync(connectionId, token);
            },
            ToConnectionSecretsResource,
            cancellationToken
        );
    }

    /// <summary>
    /// Generates a key pair that a connection signs or decrypts with. Its private half never leaves the server; its
    /// public half, which the operator registers at the provider, is read from the <c>public-key</c> route.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="tenantId">The identifier of the OpenID Tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="request">The type, size or curve, use, algorithm and lifecycle of the key pair.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="201">The key pair's metadata.</response>
    /// <response code="400">The request does not describe a key pair with a use and an algorithm, opts it in to an
    /// automatic rollover, or a key pair cannot be generated from its parameters.</response>
    /// <response code="404">The connection does not exist.</response>
    /// <response code="409">The connection's strategy presents no credential or is not registered, or the connection
    /// already holds a secret with the generated identifier.</response>
    [EndpointName("api/connections/secrets/create")]
    internal virtual async ValueTask<IResult> CreateSecretAsync(
        HttpContext httpContext,
        [FromRoute] string tenantId,
        [FromRoute] string connectionId,
        [FromBody] CreateSecretRequest request,
        CancellationToken cancellationToken
    )
    {
        var tenantScope = TenantScopeResource.For(tenantId);

        var authorizationFailure = await GetAuthorizationFailureAsync(
            httpContext,
            tenantScope,
            Operations.Create,
            cancellationToken
        );
        if (authorizationFailure is not null)
        {
            return authorizationFailure;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IConnectionStore>();

        var connection = await store.GetOrDefaultAsync(connectionId, cancellationToken);
        if (connection is null)
        {
            return ManagementProblems.ResourceNotFound();
        }

        var credentialRefusal = GetCredentialRefusalOrDefault(connection);
        if (credentialRefusal is not null)
        {
            return credentialRefusal;
        }

        var creation = await BuildKeyPairAsync(connection, request, cancellationToken);
        if (creation.IsRefused)
        {
            return creation.Refusal;
        }

        await store.AddSecretAsync(connectionId, creation.Secret, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);

        var secretValues = ToSecretValues(creation.Secret);
        await ManagementAuditRecorder.RecordConnectionSecretChangedAsync(
            httpContext,
            connection.TenantId,
            connection.ConnectionId,
            creation.Secret.SecretId,
            ResourceChangeTypes.Created,
            secretValues
        );

        return ToCreatedResult(httpContext, connection, creation.Secret);
    }

    /// <summary>
    /// Stores a shared secret that the connection's provider issued. The value is stored protected and is returned by
    /// no route, not even by this one.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="tenantId">The identifier of the OpenID Tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="request">The value the provider issued and when it expires.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="201">The shared secret's metadata.</response>
    /// <response code="400">The value is empty, too long or not printable ASCII, or the expiry is past.</response>
    /// <response code="404">The connection does not exist.</response>
    /// <response code="409">The connection's strategy presents no credential or is not registered, or the connection
    /// already holds a secret with the generated identifier.</response>
    [EndpointName("api/connections/secrets/create-shared")]
    internal virtual async ValueTask<IResult> CreateSharedSecretAsync(
        HttpContext httpContext,
        [FromRoute] string tenantId,
        [FromRoute] string connectionId,
        [FromBody] CreateConnectionSharedSecretRequest request,
        CancellationToken cancellationToken
    )
    {
        DisposeWithResponse(httpContext, request.Value);

        var tenantScope = TenantScopeResource.For(tenantId);

        var authorizationFailure = await GetAuthorizationFailureAsync(
            httpContext,
            tenantScope,
            Operations.Create,
            cancellationToken
        );
        if (authorizationFailure is not null)
        {
            return authorizationFailure;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IConnectionStore>();

        var connection = await store.GetOrDefaultAsync(connectionId, cancellationToken);
        if (connection is null)
        {
            return ManagementProblems.ResourceNotFound();
        }

        var credentialRefusal = GetCredentialRefusalOrDefault(connection);
        if (credentialRefusal is not null)
        {
            return credentialRefusal;
        }

        var creation = await BuildSharedSecretAsync(
            connection,
            request.Value,
            request.ExpiresWhen,
            cancellationToken
        );
        if (creation.IsRefused)
        {
            return creation.Refusal;
        }

        await store.AddSecretAsync(connectionId, creation.Secret, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);

        var secretValues = ToSecretValues(creation.Secret);
        await ManagementAuditRecorder.RecordConnectionSecretChangedAsync(
            httpContext,
            connection.TenantId,
            connection.ConnectionId,
            creation.Secret.SecretId,
            ResourceChangeTypes.Created,
            secretValues
        );

        return ToCreatedResult(httpContext, connection, creation.Secret);
    }

    /// <summary>
    /// Gets the metadata of one credential of a connection.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="tenantId">The identifier of the OpenID Tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="secretId">The identifier of the secret.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="200">The credential's metadata, without its value.</response>
    /// <response code="404">The connection or the secret does not exist.</response>
    [EndpointName("api/connections/secrets/get-one")]
    internal virtual async ValueTask<IResult> GetSecretAsync(
        HttpContext httpContext,
        [FromRoute] string tenantId,
        [FromRoute] string connectionId,
        [FromRoute] string secretId,
        CancellationToken cancellationToken
    )
    {
        var tenantScope = TenantScopeResource.For(tenantId);
        return await ProcessGetAsync(
            httpContext,
            tenantScope,
            Operations.Read,
            async token =>
            {
                await using var storeManager = await StoreManagerFactory.CreateAsync(token);
                var store = storeManager.GetStore<IConnectionStore>();
                var secret = await store.GetSecretOrDefaultAsync(connectionId, secretId, token);
                return secret?.Value;
            },
            ToSecretResource,
            cancellationToken
        );
    }

    /// <summary>
    /// Gets the public half of a connection's key pair as a JSON Web Key and in PEM, which the operator registers at
    /// the provider.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="tenantId">The identifier of the OpenID Tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="secretId">The identifier of the secret.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="200">The public key.</response>
    /// <response code="404">The connection or the secret does not exist, or the secret is a shared secret, which has no
    /// public half.</response>
    [EndpointName("api/connections/secrets/get-public-key")]
    internal virtual async ValueTask<IResult> GetPublicKeyAsync(
        HttpContext httpContext,
        [FromRoute] string tenantId,
        [FromRoute] string connectionId,
        [FromRoute] string secretId,
        CancellationToken cancellationToken
    )
    {
        var tenantScope = TenantScopeResource.For(tenantId);
        return await ProcessGetAsync(
            httpContext,
            tenantScope,
            Operations.Read,
            async token =>
            {
                await using var storeManager = await StoreManagerFactory.CreateAsync(token);
                var store = storeManager.GetStore<IConnectionStore>();
                var secret = await store.GetSecretOrDefaultAsync(connectionId, secretId, token);
                return secret?.Value;
            },
            // The public key is read from its stored public half, so no master key is loaded (ADR-1268).
            SecretPublicKeyConverter.Convert,
            cancellationToken
        );
    }

    /// <summary>
    /// Rotates a connection's credential: adds a replacement beside it, and can bound its expiry.
    /// </summary>
    /// <remarks>
    /// The replacement of a shared secret is the value the provider issued, and the connection presents it as soon as
    /// it is stored. The replacement of a key pair is generated with the same type, size or curve, use and algorithm,
    /// and the connection signs with it from the activation the request names. Both credentials stay stored until the
    /// rotated one expires or is deleted, so deleting a wrong replacement brings the rotated one back into use.
    /// Rotation is authorized as the create and the update it performs.
    /// </remarks>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="tenantId">The identifier of the OpenID Tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="secretId">The identifier of the secret to rotate.</param>
    /// <param name="request">The replacement and the expiry of the rotated secret.</param>
    /// <param name="ifMatch">The optional <c>If-Match</c> header that must match the rotated secret. It accepts
    /// <c>*</c>, a quoted strong entity tag or a comma-separated list of them, or the bare
    /// <c>concurrencyToken</c>.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="201">The replacement's metadata.</response>
    /// <response code="400">The request names no value for a shared secret or one that is not valid, a value or no
    /// activation for a key pair, an activation for a shared secret, or an expiry that is past.</response>
    /// <response code="404">The connection or the secret does not exist.</response>
    /// <response code="409">The connection's strategy presents no credential or is not registered, or the connection
    /// already holds a secret with the generated identifier.</response>
    /// <response code="412">The <c>If-Match</c> header does not match the rotated secret's current entity tag, is
    /// malformed, or another request changed the connection or its secrets after this request read them.</response>
    [EndpointName("api/connections/secrets/rotate")]
    internal virtual async ValueTask<IResult> RotateSecretAsync(
        HttpContext httpContext,
        [FromRoute] string tenantId,
        [FromRoute] string connectionId,
        [FromRoute] string secretId,
        [FromBody] RotateConnectionSecretRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken
    )
    {
        DisposeWithResponse(httpContext, request.Value);

        var tenantScope = TenantScopeResource.For(tenantId);

        var createFailure = await GetAuthorizationFailureAsync(
            httpContext,
            tenantScope,
            Operations.Create,
            cancellationToken
        );
        if (createFailure is not null)
        {
            return createFailure;
        }

        var updateFailure = await GetAuthorizationFailureAsync(
            httpContext,
            tenantScope,
            Operations.Update,
            cancellationToken
        );
        if (updateFailure is not null)
        {
            return updateFailure;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IConnectionStore>();

        var connection = await store.GetOrDefaultAsync(connectionId, cancellationToken);
        if (connection is null)
        {
            return ManagementProblems.ResourceNotFound();
        }

        var credentialRefusal = GetCredentialRefusalOrDefault(connection);
        if (credentialRefusal is not null)
        {
            return credentialRefusal;
        }

        var secret = FindSecretOrDefault(connection, secretId);
        if (secret is null)
        {
            return ManagementProblems.ResourceNotFound();
        }

        var preconditionError = ManagementEntityTags.GetIfMatchErrorOrDefault(
            ifMatch,
            secret.ConcurrencyToken,
            "secret"
        );
        if (preconditionError is not null)
        {
            return ToErrorResult(preconditionError);
        }

        var creation = await BuildReplacementAsync(connection, secret, request, cancellationToken);
        if (creation.IsRefused)
        {
            return creation.Refusal;
        }

        // The replacement is added beside the rotated credential in one unit of work (ADR-1320).
        await store.AddSecretAsync(connectionId, creation.Secret, cancellationToken);

        var shortened = GetShortenedSecretOrDefault(secret, request.RotatedExpiresWhen);
        if (shortened is not null)
        {
            await store.UpdateSecretAsync(connectionId, shortened, cancellationToken);
        }

        await storeManager.SaveChangesAsync(cancellationToken);

        var replacementValues = ToSecretValues(creation.Secret);
        await ManagementAuditRecorder.RecordConnectionSecretChangedAsync(
            httpContext,
            connection.TenantId,
            connection.ConnectionId,
            creation.Secret.SecretId,
            ResourceChangeTypes.Created,
            replacementValues
        );
        if (shortened is not null)
        {
            var shortenedValues = ToSecretValues(shortened);
            await ManagementAuditRecorder.RecordConnectionSecretChangedAsync(
                httpContext,
                connection.TenantId,
                connection.ConnectionId,
                shortened.SecretId,
                ResourceChangeTypes.Updated,
                shortenedValues
            );
        }

        return ToCreatedResult(httpContext, connection, creation.Secret);
    }

    /// <summary>
    /// Updates the metadata of a connection's credential. Its value and key material are immutable; rotate it to
    /// replace them. A shared secret's metadata is its expiry alone, which it also retires at.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="tenantId">The identifier of the OpenID Tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="secretId">The identifier of the secret.</param>
    /// <param name="request">The new metadata.</param>
    /// <param name="ifMatch">The optional <c>If-Match</c> header that must match the current secret. It accepts
    /// <c>*</c>, a quoted strong entity tag or a comma-separated list of them, or the bare
    /// <c>concurrencyToken</c>.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="204">The credential was updated.</response>
    /// <response code="400">The new metadata is not valid for the secret: an unsupported use or algorithm, a key pair
    /// without a use or an algorithm, a shared secret with a use, an algorithm, an activation or a retirement, or an
    /// incoherent lifecycle.</response>
    /// <response code="404">The connection or the secret does not exist.</response>
    /// <response code="409">The connection's strategy presents no credential or is not registered.</response>
    /// <response code="412">The supplied <c>If-Match</c> header does not match the current secret's entity tag, or is
    /// malformed.</response>
    [EndpointName("api/connections/secrets/update")]
    internal virtual async ValueTask<IResult> UpdateSecretAsync(
        HttpContext httpContext,
        [FromRoute] string tenantId,
        [FromRoute] string connectionId,
        [FromRoute] string secretId,
        [FromBody] UpdateSecretRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        CancellationToken cancellationToken
    )
    {
        var tenantScope = TenantScopeResource.For(tenantId);

        var authorizationFailure = await GetAuthorizationFailureAsync(
            httpContext,
            tenantScope,
            Operations.Update,
            cancellationToken
        );
        if (authorizationFailure is not null)
        {
            return authorizationFailure;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IConnectionStore>();

        var connection = await store.GetOrDefaultAsync(connectionId, cancellationToken);
        if (connection is null)
        {
            return ManagementProblems.ResourceNotFound();
        }

        var credentialRefusal = GetCredentialRefusalOrDefault(connection);
        if (credentialRefusal is not null)
        {
            return credentialRefusal;
        }

        var secret = FindSecretOrDefault(connection, secretId);
        if (secret is null)
        {
            return ManagementProblems.ResourceNotFound();
        }

        var preconditionError = ManagementEntityTags.GetIfMatchErrorOrDefault(
            ifMatch,
            secret.ConcurrencyToken,
            "secret"
        );
        if (preconditionError is not null)
        {
            return ToErrorResult(preconditionError);
        }

        var isKeyPair = secret.HasPublicKey();
        if (isKeyPair && (request.Use is null || request.Algorithm is null))
        {
            return BadRequest(KeyPairNamesItsUseDetail);
        }

        if (
            !isKeyPair
            && (
                request.Use is not null
                || request.Algorithm is not null
                || request.ActivatesWhen is not null
                || request.RetiresWhen is not null
            )
        )
        {
            return BadRequest(SharedSecretHasItsExpiryAloneDetail);
        }

        // A shared secret is presented until it expires, so its retirement follows its expiry, later or earlier.
        var metadata = isKeyPair
            ? request
            : new UpdateSecretRequest
            {
                ExpiresWhen = request.ExpiresWhen,
                RetiresWhen = request.ExpiresWhen,
            };

        var metadataError = SecretValidator.ValidateUpdate(secret, metadata);
        if (metadataError is not null)
        {
            return ToErrorResult(metadataError);
        }

        var updated = WithUpdate(secret, metadata);

        await store.UpdateSecretAsync(connectionId, updated, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);

        var secretValues = ToSecretValues(updated);
        await ManagementAuditRecorder.RecordConnectionSecretChangedAsync(
            httpContext,
            connection.TenantId,
            connection.ConnectionId,
            updated.SecretId,
            ResourceChangeTypes.Updated,
            secretValues
        );

        return TypedResults.NoContent();
    }

    /// <summary>
    /// Deletes a connection's credential, which is used no more from the next request on.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> for the current request.</param>
    /// <param name="tenantId">The identifier of the OpenID Tenant.</param>
    /// <param name="connectionId">The identifier of the connection.</param>
    /// <param name="secretId">The identifier of the secret.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <response code="204">The credential was deleted.</response>
    /// <response code="404">The connection or the secret does not exist.</response>
    /// <response code="409">The connection holds no such secret, and its strategy presents no credential or is not
    /// registered.</response>
    [EndpointName("api/connections/secrets/delete")]
    internal virtual async ValueTask<IResult> DeleteSecretAsync(
        HttpContext httpContext,
        [FromRoute] string tenantId,
        [FromRoute] string connectionId,
        [FromRoute] string secretId,
        CancellationToken cancellationToken
    )
    {
        var tenantScope = TenantScopeResource.For(tenantId);

        var authorizationFailure = await GetAuthorizationFailureAsync(
            httpContext,
            tenantScope,
            Operations.Delete,
            cancellationToken
        );
        if (authorizationFailure is not null)
        {
            return authorizationFailure;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IConnectionStore>();

        var connection = await store.GetOrDefaultAsync(connectionId, cancellationToken);
        if (connection is null)
        {
            return ManagementProblems.ResourceNotFound();
        }

        // A credential the connection holds can always be deleted, also when its strategy isn't registered.
        var secret = FindSecretOrDefault(connection, secretId);
        if (secret is null)
        {
            return GetCredentialRefusalOrDefault(connection)
                ?? ManagementProblems.ResourceNotFound();
        }

        await store.RemoveSecretAsync(connectionId, secret.SecretId, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);

        var secretValues = ToSecretValues(secret);
        await ManagementAuditRecorder.RecordConnectionSecretChangedAsync(
            httpContext,
            connection.TenantId,
            connection.ConnectionId,
            secret.SecretId,
            ResourceChangeTypes.Deleted,
            secretValues
        );

        return TypedResults.NoContent();
    }
}
