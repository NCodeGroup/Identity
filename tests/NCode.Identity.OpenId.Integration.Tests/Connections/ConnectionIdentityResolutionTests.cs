// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.Persistence.Stores;
using NCode.Jose;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Connections;

// An identity a connection authenticated resolves by its connection and subject alone, and links only by a join key of
// one kind that belongs to one principal (ADR-1035, ADR-1564).
public class ConnectionIdentityResolutionTests
{
    private const string Subject = "Upstream-Subject-1";
    private const string OtherSubject = "Upstream-Subject-2";
    private const string JoinValue = "shared@example.test";
    private const string EmployeeIdClaim = "employee_id";
    private const string EmployeeIdVerifiedClaim = "employee_id_verified";
    private const string ClientId = "it-resolution-client";

    private static Dictionary<string, object> JoinsOnEmail { get; } = new();

    private static Dictionary<string, object> JoinsOnEmployeeId { get; } =
        new()
        {
            ["federated_identity_join_claim"] = EmployeeIdClaim,
            ["federated_identity_verified_claim"] = EmployeeIdVerifiedClaim,
        };

    private static Claim[] VerifiedEmail { get; } =
    [new("email", JoinValue), new("email_verified", "true")];

    private static Claim[] VerifiedEmployeeId { get; } =
    [new(EmployeeIdClaim, JoinValue), new(EmployeeIdVerifiedClaim, "true")];

    #region Scaffolding

    private static async ValueTask<HostApplicationFactory> CreateFactoryAsync(
        CancellationToken cancellationToken
    )
    {
        var factory = new HostApplicationFactory();
        // Seeding a client serves the tenant once, which persists it.
        await factory.SeedPublicClientAsync(ClientId, [], cancellationToken);
        return factory;
    }

    private static async ValueTask<string> SeedConnectionAsync(
        HostApplicationFactory factory,
        string name,
        IReadOnlyDictionary<string, object> settings,
        CancellationToken cancellationToken
    )
    {
        var connectionId = $"cid-{Guid.NewGuid():N}";
        using var scope = factory.CreateTenantScope();
        var storeManagerFactory = scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        await storeManager
            .GetStore<IConnectionStore>()
            .AddAsync(
                new PersistedConnection
                {
                    TenantId = HostApplicationFactory.TenantId,
                    ConnectionId = connectionId,
                    Name = name,
                    Strategy = ConnectionStrategyNames.Local,
                    DisplayName = name,
                    IsSystem = false,
                    IsEnabled = true,
                    Options = JsonSerializer.SerializeToElement(new { store = "default" }),
                    Settings = new PersistedConnectionSettings
                    {
                        TenantId = HostApplicationFactory.TenantId,
                        ConnectionId = connectionId,
                        Value = JsonSerializer.SerializeToElement(settings),
                    },
                },
                cancellationToken
            );
        await storeManager.SaveChangesAsync(cancellationToken);
        return connectionId;
    }

    // Seeds a principal whose one identity already asserts the join key.
    private static async ValueTask<string> SeedPrincipalAsync(
        HostApplicationFactory factory,
        string connectionId,
        string subject,
        FederatedIdentityJoinKey joinKey,
        CancellationToken cancellationToken
    )
    {
        var principalId = $"pid-{Guid.NewGuid():N}";
        using var scope = factory.CreateTenantScope();
        var storeManagerFactory = scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        await storeManager
            .GetStore<IFederatedPrincipalStore>()
            .AddAsync(
                new PersistedFederatedPrincipal
                {
                    TenantId = HostApplicationFactory.TenantId,
                    PrincipalId = principalId,
                    ConcurrencyToken = string.Empty,
                },
                cancellationToken
            );
        await storeManager
            .GetStore<IFederatedIdentityStore>()
            .AddAsync(
                new PersistedFederatedIdentity
                {
                    TenantId = HostApplicationFactory.TenantId,
                    FederatedIdentityId = $"fid-{Guid.NewGuid():N}",
                    PrincipalId = principalId,
                    ConnectionId = connectionId,
                    Issuer = null,
                    Subject = subject,
                    JoinKey = joinKey,
                    ConcurrencyToken = string.Empty,
                },
                cancellationToken
            );
        await storeManager.SaveChangesAsync(cancellationToken);
        return principalId;
    }

    // Resolves an identity the way a sign-in path does once its connection authenticated it.
    private static async ValueTask<string> ResolveAsync(
        HostApplicationFactory factory,
        string connectionId,
        string subject,
        IReadOnlyList<Claim> claims,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope();
        var serviceProvider = scope.ServiceProvider;
        await using var openIdContext = await serviceProvider
            .GetRequiredService<IOpenIdContextFactory>()
            .CreateForBackgroundAsync(
                serviceProvider,
                HostApplicationFactory.TenantId,
                cancellationToken
            );
        var connection = await serviceProvider
            .GetRequiredService<IConnectionResolver>()
            .GetByIdOrDefaultAsync(openIdContext, connectionId, cancellationToken);
        Assert.NotNull(connection);

        var identity = new ConnectionIdentity
        {
            Connection = connection,
            Subject = subject,
            Issuer = "https://upstream.example.test",
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")),
        };
        return await serviceProvider
            .GetRequiredService<IPrincipalResolver>()
            .ResolvePrincipalIdAsync(openIdContext, identity, cancellationToken);
    }

    // Resolves what an upstream provider asserted the way a sign-in path does: through the host's principal factory.
    private static async ValueTask<string> ResolveUpstreamAsync(
        HostApplicationFactory factory,
        string connectionId,
        string subject,
        string trustedEmailDomain,
        CancellationToken cancellationToken
    )
    {
        using var scope = factory.CreateTenantScope();
        var serviceProvider = scope.ServiceProvider;
        await using var openIdContext = await serviceProvider
            .GetRequiredService<IOpenIdContextFactory>()
            .CreateForBackgroundAsync(
                serviceProvider,
                HostApplicationFactory.TenantId,
                cancellationToken
            );
        var connection = await serviceProvider
            .GetRequiredService<IConnectionResolver>()
            .GetByIdOrDefaultAsync(openIdContext, connectionId, cancellationToken);
        Assert.NotNull(connection);

        var upstreamIdentity = new UpstreamIdentity
        {
            Subject = subject,
            Issuer = "https://upstream.example.test",
            Claims = VerifiedEmail,
            ClaimMapping = new ConnectionClaimMapping
            {
                TrustedEmailDomains = [trustedEmailDomain],
            },
            DefaultClaims = new Dictionary<string, IReadOnlyList<string>> { ["email"] = ["email"] },
        };
        var user = await serviceProvider
            .GetRequiredService<IUpstreamPrincipalFactory>()
            .CreateAsync(openIdContext, connection, upstreamIdentity, "test", cancellationToken);
        var identity = new ConnectionIdentity
        {
            Connection = connection,
            Subject = upstreamIdentity.Subject,
            Issuer = upstreamIdentity.Issuer,
            User = user,
        };
        return await serviceProvider
            .GetRequiredService<IPrincipalResolver>()
            .ResolvePrincipalIdAsync(openIdContext, identity, cancellationToken);
    }

    #endregion

    #region ResolvePrincipalIdAsync Tests

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenTheSameIdentityReturns_ResolvesToOnePrincipal()
    {
        await using var factory = await CreateFactoryAsync(CancellationToken.None);
        var connectionId = await SeedConnectionAsync(
            factory,
            "upstream",
            JoinsOnEmail,
            CancellationToken.None
        );

        var first = await ResolveAsync(factory, connectionId, Subject, [], CancellationToken.None);
        var second = await ResolveAsync(factory, connectionId, Subject, [], CancellationToken.None);
        var otherCase = await ResolveAsync(
            factory,
            connectionId,
            Subject.ToUpperInvariant(),
            [],
            CancellationToken.None
        );

        Assert.Equal(first, second);
        // A subject is a case-sensitive string (OpenID Connect Core 1.0 §2).
        Assert.NotEqual(first, otherCase);
    }

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenTheSubjectIsAnotherPrincipalsId_ResolvesToADifferentPrincipal()
    {
        await using var factory = new HostApplicationFactory();
        var victimPrincipalId = await factory.SeedPasswordlessLocalAccountAsync(
            "victim",
            CancellationToken.None
        );
        var connectionId = await SeedConnectionAsync(
            factory,
            "upstream",
            JoinsOnEmail,
            CancellationToken.None
        );

        var principalId = await ResolveAsync(
            factory,
            connectionId,
            victimPrincipalId,
            [],
            CancellationToken.None
        );

        Assert.NotEqual(victimPrincipalId, principalId);
    }

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenTheSubjectNamesTheActingClient_DoesNotResolveToTheClient()
    {
        await using var factory = await CreateFactoryAsync(CancellationToken.None);
        string clientPrincipalId;
        using (var scope = factory.CreateTenantScope())
        {
            var storeManagerFactory =
                scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
            await using var storeManager = await storeManagerFactory.CreateAsync(
                CancellationToken.None
            );
            var client = await storeManager
                .GetStore<IClientStore>()
                .GetOrDefaultAsync(ClientId, CancellationToken.None);
            Assert.NotNull(client);
            clientPrincipalId = client.PrincipalId;
        }

        var connectionId = await SeedConnectionAsync(
            factory,
            "upstream",
            JoinsOnEmail,
            CancellationToken.None
        );

        var principalId = await ResolveAsync(
            factory,
            connectionId,
            clientPrincipalId,
            [
                new Claim(JoseClaimNames.Payload.Sub, clientPrincipalId),
                new Claim(JoseClaimNames.Payload.ClientId, ClientId),
            ],
            CancellationToken.None
        );

        Assert.NotEqual(clientPrincipalId, principalId);
    }

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenTheJoinClaimsDiffer_ResolvesToTwoPrincipals()
    {
        await using var factory = await CreateFactoryAsync(CancellationToken.None);
        var emailConnectionId = await SeedConnectionAsync(
            factory,
            "email",
            JoinsOnEmail,
            CancellationToken.None
        );
        var employeeConnectionId = await SeedConnectionAsync(
            factory,
            "employee",
            JoinsOnEmployeeId,
            CancellationToken.None
        );

        var first = await ResolveAsync(
            factory,
            employeeConnectionId,
            Subject,
            VerifiedEmployeeId,
            CancellationToken.None
        );
        var second = await ResolveAsync(
            factory,
            emailConnectionId,
            OtherSubject,
            VerifiedEmail,
            CancellationToken.None
        );

        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolvePrincipalIdAsync_WhenTheJoinClaimIsTheSame_ResolvesToOnePrincipal(
        bool joinsOnEmployeeId
    )
    {
        var settings = joinsOnEmployeeId ? JoinsOnEmployeeId : JoinsOnEmail;
        var claims = joinsOnEmployeeId ? VerifiedEmployeeId : VerifiedEmail;
        await using var factory = await CreateFactoryAsync(CancellationToken.None);
        var firstConnectionId = await SeedConnectionAsync(
            factory,
            "first",
            settings,
            CancellationToken.None
        );
        var secondConnectionId = await SeedConnectionAsync(
            factory,
            "second",
            settings,
            CancellationToken.None
        );

        var first = await ResolveAsync(
            factory,
            firstConnectionId,
            Subject,
            claims,
            CancellationToken.None
        );
        var second = await ResolveAsync(
            factory,
            secondConnectionId,
            OtherSubject,
            claims,
            CancellationToken.None
        );

        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("example.test", true)]
    [InlineData("other.test", false)]
    public async Task ResolvePrincipalIdAsync_WhenAProviderAssertsAVerifiedEmail_LinksOnlyInATrustedDomain(
        string trustedEmailDomain,
        bool isLinked
    )
    {
        await using var factory = await CreateFactoryAsync(CancellationToken.None);
        var firstConnectionId = await SeedConnectionAsync(
            factory,
            "first",
            JoinsOnEmail,
            CancellationToken.None
        );
        var secondConnectionId = await SeedConnectionAsync(
            factory,
            "second",
            JoinsOnEmail,
            CancellationToken.None
        );

        var first = await ResolveUpstreamAsync(
            factory,
            firstConnectionId,
            Subject,
            "example.test",
            CancellationToken.None
        );
        var second = await ResolveUpstreamAsync(
            factory,
            secondConnectionId,
            OtherSubject,
            trustedEmailDomain,
            CancellationToken.None
        );

        Assert.Equal(isLinked, first == second);
    }

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenTheJoinKeyBelongsToTwoPrincipals_ResolvesToANewPrincipal()
    {
        var joinKey = new FederatedIdentityJoinKey("email", JoinValue);
        await using var factory = await CreateFactoryAsync(CancellationToken.None);
        var connectionId = await SeedConnectionAsync(
            factory,
            "upstream",
            JoinsOnEmail,
            CancellationToken.None
        );
        var firstPrincipalId = await SeedPrincipalAsync(
            factory,
            connectionId,
            Subject,
            joinKey,
            CancellationToken.None
        );
        var secondPrincipalId = await SeedPrincipalAsync(
            factory,
            connectionId,
            OtherSubject,
            joinKey,
            CancellationToken.None
        );

        var principalId = await ResolveAsync(
            factory,
            connectionId,
            "Upstream-Subject-3",
            VerifiedEmail,
            CancellationToken.None
        );

        Assert.NotEqual(firstPrincipalId, principalId);
        Assert.NotEqual(secondPrincipalId, principalId);
    }

    #endregion
}
