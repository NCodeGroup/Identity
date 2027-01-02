// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.Claims;
using NCode.Identity.Cryptography;
using NCode.Identity.Dispatch;
using NCode.Identity.Events;
using NCode.Identity.Mail;
using NCode.Identity.OpenId;
using NCode.Identity.OpenId.Authentication;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Management;
using NCode.Identity.RateLimiting;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Server.DevelopmentEnvironment.OpenApi;
using NCode.Identity.Server.OpenApi;
using NCode.Identity.Settings;
using NCode.Identity.WebAuthn;
using NCode.Jose;
using NCode.Jwt;
using NCode.Registration;
using NCode.Secrets;

namespace NCode.Identity.Server;

/// <summary>
/// Provides the default implementation of <see cref="IIdentityServerBuilder"/>.
/// </summary>
internal sealed class IdentityServerBuilder : IIdentityServerBuilder
{
    /// <inheritdoc />
    public IServiceCollection ServiceCollection { get; }

    /// <inheritdoc />
    public IDataProtectionBuilder DataProtectionBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<MailLibrary> MailLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<SecretsLibrary> SecretsLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<SecretPersistenceLibrary> SecretPersistenceLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<JoseLibrary> JoseLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<WebAuthnLibrary> WebAuthnLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<JwtLibrary> JwtLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<OpenIdClientLibrary> OpenIdClientLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<SettingsLibrary> SettingsLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<ClaimsLibrary> ClaimsLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<CryptographyLibrary> CryptographyLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<OpenIdCoreLibrary> OpenIdCoreLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<OpenIdAuthenticationLibrary> OpenIdAuthenticationLibraryBuilder { get; }

    /// <inheritdoc />
    public IServiceBuilder<OpenIdManagementLibrary> OpenIdManagementLibraryBuilder { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="IdentityServerBuilder"/> class.
    /// </summary>
    /// <param name="serviceCollection">The <see cref="IServiceCollection"/> to add services to.</param>
    public IdentityServerBuilder(IServiceCollection serviceCollection)
    {
        ServiceCollection = serviceCollection;
        serviceCollection.AddRegistrationMarker<IdentityServer>();

        serviceCollection.AddEventServices();

        // The outbox dispatcher writes each job in the unit of work of its change and every replica drains it
        // (ADR-1558); a composition without a store removes IJobDispatcher and calls
        // GetBuilder<DispatchLibrary>().AddInProcessJobDispatcher() and sets Dispatch:Drain:Enabled to false, so the
        // drainer never reads the store it lacks.
        serviceCollection.AddDispatchServices().AddOutboxJobDispatcher();

        // Mail is queued through the job dispatcher; the host registers the transport that delivers it (ADR-1532).
        MailLibraryBuilder = serviceCollection.AddMailServices();

        // The request rate limiter judges the limits every endpoint group registers, in the shared coordination
        // counters (ADR-1246).
        var rateLimitingLibraryBuilder = serviceCollection.AddRateLimitingServices();

        DataProtectionBuilder = serviceCollection.AddDataProtection();
        SecretsLibraryBuilder = serviceCollection.AddSecretsLibrary();
        SecretPersistenceLibraryBuilder = SecretsLibraryBuilder.AddPersistenceLibrary();

        JoseLibraryBuilder = SecretsLibraryBuilder.AddJoseLibrary();
        WebAuthnLibraryBuilder = JoseLibraryBuilder.AddWebAuthnLibrary();
        JwtLibraryBuilder = JoseLibraryBuilder.AddJwtLibrary();
        OpenIdClientLibraryBuilder = JwtLibraryBuilder.AddOpenIdClientLibrary();

        SettingsLibraryBuilder = serviceCollection.AddSettingsLibrary();
        ClaimsLibraryBuilder = serviceCollection.AddClaimsLibrary();
        CryptographyLibraryBuilder = serviceCollection.AddCryptographyLibrary();

        OpenIdCoreLibraryBuilder = SettingsLibraryBuilder.AddOpenIdCoreLibrary(
            ClaimsLibraryBuilder,
            CryptographyLibraryBuilder
        );
        OpenIdAuthenticationLibraryBuilder =
            OpenIdCoreLibraryBuilder.AddOpenIdAuthenticationLibrary(
                JoseLibraryBuilder,
                rateLimitingLibraryBuilder
            );
        OpenIdManagementLibraryBuilder = OpenIdCoreLibraryBuilder.AddOpenIdManagementLibrary(
            rateLimitingLibraryBuilder
        );

        // Every configuration seeder checks the clients it creates with this validator before it stores them.
        serviceCollection.TryAddSingleton<SeededClientValidator>();

        // Every configuration seeder checks the password of an account it creates with this validator before it stores
        // it.
        serviceCollection.TryAddSingleton<SeededLocalAccountValidator>();

        serviceCollection.AddOptionsValidator<
            IdentityServerApiReferenceOptions,
            IdentityServerApiReferenceOptionsValidator
        >();

        // The OpenAPI document describes this server's own endpoints, so the composition root owns its registration and
        // grouping rather than leaving each host to re-wire it.
        serviceCollection.AddOpenApi(options =>
        {
            options.AddDocumentTransformer<TagGroupsDocumentTransformer>();
            options.AddDocumentTransformer<SecuritySchemeDocumentTransformer>();
            options.AddDocumentTransformer<TokenEndpointExamplesDocumentTransformer>();
            options.AddDocumentTransformer<BootstrapTokenExampleDocumentTransformer>();
            options.AddSchemaTransformer<RevealedSecretSchemaTransformer>();
            options.CreateSchemaReferenceId =
                RevealedSecretSchemaTransformer.CreateSchemaReferenceId;
        });
    }

    /// <inheritdoc />
    public IServiceBuilder<TNewMarker> NewBuilder<TNewMarker>()
        where TNewMarker : IRegistrationMarker<TNewMarker>, new() =>
        ServiceCollection.NewBuilder<TNewMarker>();
}
