// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Endpoints.UserInfo.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.UserInfo.Handlers;
using NCode.Identity.Registration.AspNetCore;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.Endpoints.UserInfo;

/// <summary>
/// Provides extension methods to configure services and handlers for the OpenId <c>UserInfo</c> endpoint.
/// </summary>
internal static class DefaultRegistration
{
    extension(IEndpointGroupBuilder builder)
    {
        /// <summary>
        /// Configures services and handlers for the OpenId <c>UserInfo</c> endpoint (OpenID Connect Core 5.3).
        /// </summary>
        public void AddUserInfoEndpoint()
        {
            builder.AddEndpoint<DefaultUserInfoEndpointProvider>();

            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetUserInfoClaimsCommand>,
                DefaultGetUserInfoClaimsHandler
            >();

            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetUserInfoClaimsCommand>,
                DefaultGetRequestedUserInfoClaimsHandler
            >();

            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetUserInfoClaimsCommand>,
                DefaultGetUserInfoMetadataClaimsHandler
            >();
        }
    }
}
