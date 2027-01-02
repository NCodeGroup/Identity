// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.Credentials;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Persistence.EntityFramework;
using NCode.Identity.OpenId.Persistence.EntityFramework.Accounts;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core;
using NCode.Identity.Server;

namespace NCode.Identity.Site.Guides;

public class SignInUsersSamples
{
    [Fact]
    public void SignInUsersComposeSample_Runs()
    {
        // begin-snippet: SignInUsersCompose
        var builder = WebApplication.CreateBuilder();
        var serviceCollection = builder.Services;

        var identityServer = serviceCollection.AddIdentityServer();
        identityServer.AddConfiguration(builder.Configuration);

        var persistence =
            serviceCollection.AddEntityFrameworkCorePersistence<OpenIdDbContext>();
        var localAccountStore = persistence.AddLocalAccountEntityFramework();
        serviceCollection.AddDefaultPasswordHasher();

        identityServer
            .OpenIdAuthenticationLibraryBuilder.AddLocalAccountAuthentication(
                localAccountStore
            )
            .AddInteractiveAuthentication(builder.Configuration, builder.Environment)
            .AddLocalAccountInteractiveAuthentication(
                localAccountStore,
                identityServer.MailLibraryBuilder,
                identityServer.WebAuthnLibraryBuilder
            );
        // end-snippet

        Assert.Contains(
            serviceCollection,
            x => x.ServiceType == typeof(IInteractiveCredentialVerifier)
        );
    }
}
