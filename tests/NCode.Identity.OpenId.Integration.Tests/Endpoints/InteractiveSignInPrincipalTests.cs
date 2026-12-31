// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Jose;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// The interactive sign-in resolves the subject its verifier answers within the connection alone (ADR-1035).
public class InteractiveSignInPrincipalTests
{
    #region PostLoginAsync Tests

    [Fact]
    public async Task PostLoginAsync_WhenTheAccountsIdEqualsAnotherPrincipalsId_SignsInAsTheAccountsOwnPrincipal()
    {
        await using var factory = new HostApplicationFactory();
        var victimPrincipalId = await factory.SeedPasswordlessLocalAccountAsync(
            "victim",
            CancellationToken.None
        );
        var accountPrincipalId = await factory.SeedPasswordlessLocalAccountAsync(
            victimPrincipalId,
            CancellationToken.None
        );
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.Replace(
                    ServiceDescriptor.Singleton<IInteractiveCredentialVerifier>(
                        new StubCredentialVerifier(victimPrincipalId)
                    )
                )
            )
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

        await InteractiveLogin.SignInAsync(client, "mallory", "password", CancellationToken.None);

        using var scope = factory.CreateTenantScope();
        var serviceProvider = scope.ServiceProvider;
        await using var openIdContext = await serviceProvider
            .GetRequiredService<IOpenIdContextFactory>()
            .CreateForBackgroundAsync(
                serviceProvider,
                HostApplicationFactory.TenantId,
                CancellationToken.None
            );
        var sessionService = serviceProvider.GetRequiredService<ISessionService>();
        var victimSessions = await sessionService.GetSessionsAsync(
            openIdContext,
            victimPrincipalId,
            CancellationToken.None
        );
        var accountSessions = await sessionService.GetSessionsAsync(
            openIdContext,
            accountPrincipalId,
            CancellationToken.None
        );
        Assert.Empty(victimSessions);
        Assert.Single(accountSessions);
    }

    #endregion

    #region Helpers

    // A backend whose identifiers are its own to choose, such as a host's user table.
    private sealed class StubCredentialVerifier(string subject) : IInteractiveCredentialVerifier
    {
        private string Subject { get; } = subject;

        public ValueTask<ClaimsPrincipal?> VerifyCredentialAsync(
            OpenIdContext openIdContext,
            ResolvedConnection connection,
            string username,
            Secret<char> password,
            CancellationToken cancellationToken
        )
        {
            var identity = new ClaimsIdentity(
                [
                    new Claim(JoseClaimNames.Payload.Sub, Subject),
                    new Claim(ConnectionClaimTypes.Connection, connection.ConnectionId),
                    new Claim(JoseClaimNames.Payload.Idp, connection.Name),
                    new Claim(JoseClaimNames.Payload.Tid, openIdContext.Tenant.TenantId),
                ],
                InteractiveAuthenticationDefaults.CookieSchemeName
            );
            return ValueTask.FromResult<ClaimsPrincipal?>(new ClaimsPrincipal(identity));
        }
    }

    #endregion
}
