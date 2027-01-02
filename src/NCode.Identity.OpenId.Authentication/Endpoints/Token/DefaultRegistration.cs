// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.AuthorizationCode;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Ciba;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.ClientCredentials;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.DeviceCode;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Handlers;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.JwtBearer;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Messages;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Password;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.RefreshToken;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.TokenExchange;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.Registration.AspNetCore;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Token;

/// <summary>
/// Provides extension methods to configure services and handlers for the OpenId Token endpoint.
/// </summary>
internal static class DefaultRegistration
{
    extension(IEndpointGroupBuilder builder)
    {
        /// <summary>
        /// Configures services and handlers for the OpenId Token endpoint.
        /// </summary>
        public void AddTokenEndpoint()
        {
            builder.AddEndpoint<DefaultTokenEndpointProvider>();

            builder.AddMessageFactory<TokenRequest>();
            builder.AddMessageFactory<TokenResponse>();

            var serviceCollection = builder.ServiceCollection;

            // Handlers

            serviceCollection.TryAddSingleton<
                ICommandResponseHandler<SelectTokenGrantHandlerCommand, ITokenGrantHandler>,
                DefaultSelectTokenGrantHandlerHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenRequestCommand>,
                DefaultValidateTokenRequestHandler
            >();

            // Authorization Code

            serviceCollection.TryAddEnumerableSingleton<
                ITokenGrantHandler,
                DefaultAuthorizationCodeGrantHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenGrantCommand<AuthorizationGrant>>,
                DefaultValidateAuthorizationCodeGrantHandler
            >();

            // Refresh Token

            serviceCollection.TryAddEnumerableSingleton<
                ITokenGrantHandler,
                DefaultRefreshTokenGrantHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenGrantCommand<RefreshTokenGrant>>,
                DefaultValidateRefreshTokenGrantHandler
            >();

            // Device Code

            serviceCollection.TryAddEnumerableSingleton<
                ITokenGrantHandler,
                DefaultDeviceCodeGrantHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenGrantCommand<DeviceCodeGrant>>,
                DefaultValidateDeviceCodeGrantHandler
            >();

            // CIBA (Client-Initiated Backchannel Authentication)

            serviceCollection.TryAddSingleton<
                ICibaTokenResponseService,
                DefaultCibaTokenResponseService
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ITokenGrantHandler,
                DefaultCibaGrantHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenGrantCommand<CibaGrant>>,
                DefaultValidateCibaGrantHandler
            >();

            // Client Credentials

            serviceCollection.TryAddEnumerableSingleton<
                ITokenGrantHandler,
                DefaultClientCredentialsGrantHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenGrantCommand<ClientCredentialsGrant>>,
                DefaultValidateClientCredentialsGrantHandler
            >();

            // Password

            serviceCollection.TryAddEnumerableSingleton<
                ITokenGrantHandler,
                DefaultPasswordGrantHandler
            >();

            // The password grant is unsupported until a host registers the local-account authentication capability (the
            // NCode.Identity.OpenId.Accounts.Authentication package), which replaces this default handler.
            serviceCollection.TryAddSingleton<
                ICommandResponseHandler<
                    AuthenticatePasswordGrantCommand,
                    AuthenticateSubjectDisposition
                >,
                DefaultUnsupportedPasswordGrantHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenGrantCommand<PasswordGrant>>,
                DefaultValidatePasswordGrantHandler
            >();

            // Token Exchange (RFC 8693)

            serviceCollection.TryAddSingleton<
                ISubjectTokenValidator,
                DefaultSubjectTokenValidator
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ITokenGrantHandler,
                DefaultTokenExchangeGrantHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenGrantCommand<TokenExchangeGrant>>,
                DefaultValidateTokenExchangeGrantHandler
            >();

            // JWT Bearer (RFC 7523)

            serviceCollection.TryAddEnumerableSingleton<
                ITokenGrantHandler,
                DefaultJwtBearerGrantHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ValidateTokenGrantCommand<JwtBearerGrant>>,
                DefaultValidateJwtBearerGrantHandler
            >();
        }
    }
}
