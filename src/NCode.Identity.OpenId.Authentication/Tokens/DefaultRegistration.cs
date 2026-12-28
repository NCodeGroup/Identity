// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.OpenId.Authentication.Tokens.Commands;
using NCode.Identity.OpenId.Authentication.Tokens.Handlers;
using NCode.Identity.OpenId.Authentication.Tokens.ProofOfPossession;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.Tokens;

/// <summary>
/// Provides extension methods to configure services and handlers for OpenId Token services.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdAuthenticationLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdAuthenticationLibrary> builder)
    {
        /// <summary>
        /// Configures services and handlers for OpenId Token services.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddTokenServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<ITokenService, DefaultTokenService>();
            serviceCollection.TryAddSingleton<
                IAccessTokenPolicyService,
                DefaultAccessTokenPolicyService
            >();
            serviceCollection.TryAddSingleton<IIssuedTokenValidator, DefaultIssuedTokenValidator>();
            serviceCollection.TryAddSingleton<
                IAuthorizationCodeService,
                DefaultAuthorizationCodeService
            >();

            // Sender-constrained tokens (DPoP — RFC 9449, mutual-TLS — RFC 8705). The proof's nonce and replay state
            // lives in NCode.Jose's partitioned seams, which the composition root implements over the coordination
            // primitives (AddIdentityCoordination).
            serviceCollection.TryAddSingleton<
                IProofOfPossessionService,
                DefaultProofOfPossessionService
            >();
            serviceCollection.TryAddSingleton<IDPoPProofValidator, DefaultDPoPProofValidator>();

            serviceCollection.TryAddSingleton<
                ICommandResponseHandler<
                    AuthenticateAccessTokenCommand,
                    AuthenticateAccessTokenDisposition
                >,
                DefaultAuthenticateAccessTokenHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetIdTokenSubjectClaimsCommand>,
                DefaultGetIdTokenSubjectClaimsHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetIdTokenPayloadClaimsCommand>,
                DefaultGetIdTokenPayloadClaimsHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetAccessTokenSubjectClaimsCommand>,
                DefaultGetAccessTokenSubjectClaimsHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetAccessTokenPayloadClaimsCommand>,
                DefaultGetAccessTokenPayloadClaimsHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetIdTokenSubjectClaimsCommand>,
                DefaultGetIdTokenMetadataClaimsHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetAccessTokenSubjectClaimsCommand>,
                DefaultGetAccessTokenMetadataClaimsHandler
            >();

            return builder;
        }
    }
}
