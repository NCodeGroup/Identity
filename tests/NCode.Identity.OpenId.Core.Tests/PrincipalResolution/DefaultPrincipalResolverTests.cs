// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Settings;
using NCode.Jose.Json;
using Xunit;

namespace NCode.Identity.OpenId.Core.PrincipalResolution;

public sealed class DefaultPrincipalResolverTests : BaseTests
{
    private const string PrincipalId = "principal-1";
    private const string TenantId = "tenant-1";
    private const string ClientId = "client-1";
    private const string Issuer = "https://issuer.example";
    private const string ConnectionId = "connection-1";
    private const string Subject = "upstream-subject-1";
    private const string GeneratedId = "generated-id";

    #region Scaffolding

    private OpenIdContext CreateOpenIdContext()
    {
        var context = CreateStrictMock<OpenIdContext>();
        // The resolver derives the subject through the tenant-aware context seam (ADR-1053).
        context
            .Setup(x => x.GetSubjectId(It.IsAny<ClaimsPrincipal>()))
            .Returns((ClaimsPrincipal user) => user.FindFirstValue("sub"))
            .Verifiable();
        return context.Object;
    }

    private static ResolvedConnection CreateConnection(bool isEnabled) =>
        new()
        {
            Connection = new PersistedConnection
            {
                TenantId = TenantId,
                ConnectionId = ConnectionId,
                Name = ConnectionId,
                Strategy = ConnectionStrategyNames.Local,
                DisplayName = ConnectionId,
                IsSystem = false,
                IsEnabled = isEnabled,
                Options = JsonElements.EmptyObject,
                Settings = new PersistedConnectionSettings
                {
                    TenantId = TenantId,
                    ConnectionId = ConnectionId,
                    Value = JsonElements.EmptyObject,
                },
            },
            Strategy = new Mock<IConnectionStrategy>().Object,
            Settings = new Mock<IReadOnlySettingCollection>().Object,
        };

    private static ClaimsPrincipal CreateUser(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, "test"));

    private static PersistedFederatedPrincipal Principal(string principalId) =>
        new()
        {
            TenantId = TenantId,
            PrincipalId = principalId,
            ConcurrencyToken = string.Empty,
        };

    private static PersistedFederatedIdentity Identity(string principalId) =>
        new()
        {
            TenantId = TenantId,
            FederatedIdentityId = "identity-1",
            PrincipalId = principalId,
            ConnectionId = ConnectionId,
            Issuer = Issuer,
            Subject = Subject,
            JoinKey = null,
            ConcurrencyToken = string.Empty,
        };

    private static PersistedClient CreateClient(bool isDisabled) =>
        new PersistedClientBuilder
        {
            TenantId = TenantId,
            ClientId = ClientId,
            PrincipalId = PrincipalId,
            IsDisabled = isDisabled,
        }.Build();

    private IClientPrincipalResolver CreateClientResolver(PersistedClient? client)
    {
        var resolver = CreateStrictMock<IClientPrincipalResolver>();
        resolver
            .Setup(x =>
                x.GetActingClientOrDefaultAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<IStoreManager>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(client)
            .Verifiable();
        return resolver.Object;
    }

    private DefaultPrincipalResolver CreateActingClientResolver(PersistedClient? client) =>
        new(
            CreateStrictMock<IStoreManagerFactory>().Object,
            CreateStrictMock<ICryptoService>().Object,
            CreateStrictMock<IFederatedIdentityLinkingPolicy>().Object,
            CreateClientResolver(client)
        );

    private IStoreManager CreateStoreManagerWithoutPrincipal()
    {
        var manager = CreateStrictMock<IStoreManager>();
        var principalStore = CreateStrictMock<IFederatedPrincipalStore>();
        manager
            .Setup(x => x.GetStore<IFederatedPrincipalStore>())
            .Returns(principalStore.Object)
            .Verifiable();
        principalStore
            .Setup(x => x.GetOrDefaultAsync(PrincipalId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedFederatedPrincipal?)null)
            .Verifiable();
        return manager.Object;
    }

    // An identity of a connection is found by the connection and the subject alone, so these scaffolds give no
    // principal store to look a subject up in, and the strict client resolver throws when it is read.
    private DefaultPrincipalResolver CreateIdentityResolver(
        Mock<IStoreManager>? manager = null,
        Mock<IFederatedIdentityLinkingPolicy>? linkingPolicy = null,
        Mock<ICryptoService>? crypto = null
    )
    {
        var factory = CreateStrictMock<IStoreManagerFactory>();
        if (manager is not null)
        {
            factory
                .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(manager.Object)
                .Verifiable();
            manager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        }

        return new DefaultPrincipalResolver(
            factory.Object,
            (crypto ?? CreateStrictMock<ICryptoService>()).Object,
            (linkingPolicy ?? CreateStrictMock<IFederatedIdentityLinkingPolicy>()).Object,
            CreateStrictMock<IClientPrincipalResolver>().Object
        );
    }

    private OpenIdContext CreateTenantContext()
    {
        var context = CreateStrictMock<OpenIdContext>();
        var tenant = CreateStrictMock<OpenIdTenant>();
        tenant.Setup(x => x.TenantId).Returns(TenantId).Verifiable();
        context.Setup(x => x.Tenant).Returns(tenant.Object).Verifiable();
        return context.Object;
    }

    private static ConnectionIdentity CreateConnectionIdentity(
        string subject = Subject,
        bool isEnabled = true
    ) =>
        new()
        {
            Connection = CreateConnection(isEnabled),
            Subject = subject,
            Issuer = Issuer,
            // The claims name another subject and a client, which resolve nothing.
            User = CreateUser(new Claim("sub", PrincipalId), new Claim("client_id", ClientId)),
        };

    private Mock<IFederatedIdentityStore> SetupIdentityStore(
        Mock<IStoreManager> manager,
        PersistedFederatedIdentity? existing,
        string subject = Subject
    )
    {
        var identityStore = CreateStrictMock<IFederatedIdentityStore>();
        manager
            .Setup(x => x.GetStore<IFederatedIdentityStore>())
            .Returns(identityStore.Object)
            .Verifiable();
        identityStore
            .Setup(x =>
                x.GetByConnectionSubjectAsync(ConnectionId, subject, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(existing)
            .Verifiable();
        return identityStore;
    }

    #endregion

    #region ResolvePrincipalIdOrDefaultAsync Tests

    [Fact]
    public async Task ResolvePrincipalIdOrDefaultAsync_WhenSubjectIsPrincipalId_ReturnsIt()
    {
        var manager = CreateStrictMock<IStoreManager>();
        var principalStore = CreateStrictMock<IFederatedPrincipalStore>();

        manager
            .Setup(x => x.GetStore<IFederatedPrincipalStore>())
            .Returns(principalStore.Object)
            .Verifiable();
        principalStore
            .Setup(x => x.GetOrDefaultAsync(PrincipalId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Principal(PrincipalId))
            .Verifiable();

        var resolver = new DefaultPrincipalResolver(
            CreateStrictMock<IStoreManagerFactory>().Object,
            CreateStrictMock<ICryptoService>().Object,
            CreateStrictMock<IFederatedIdentityLinkingPolicy>().Object,
            CreateStrictMock<IClientPrincipalResolver>().Object
        );

        var result = await resolver.ResolvePrincipalIdOrDefaultAsync(
            CreateOpenIdContext(),
            CreateUser(new Claim("sub", PrincipalId)),
            manager.Object,
            CancellationToken.None
        );

        Assert.Equal(PrincipalId, result);
    }

    [Fact]
    public async Task ResolvePrincipalIdOrDefaultAsync_WhenNoSubjectClaim_ReturnsNull()
    {
        var manager = CreateStrictMock<IStoreManager>();

        var resolver = new DefaultPrincipalResolver(
            CreateStrictMock<IStoreManagerFactory>().Object,
            CreateStrictMock<ICryptoService>().Object,
            CreateStrictMock<IFederatedIdentityLinkingPolicy>().Object,
            CreateStrictMock<IClientPrincipalResolver>().Object
        );

        var result = await resolver.ResolvePrincipalIdOrDefaultAsync(
            CreateOpenIdContext(),
            CreateUser(),
            manager.Object,
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task ResolvePrincipalIdOrDefaultAsync_WhenAClientActsForItself_ReturnsItsPrincipal()
    {
        var resolver = CreateActingClientResolver(CreateClient(isDisabled: false));

        var result = await resolver.ResolvePrincipalIdOrDefaultAsync(
            CreateOpenIdContext(),
            CreateUser(new Claim("sub", PrincipalId), new Claim("client_id", ClientId)),
            CreateStoreManagerWithoutPrincipal(),
            CancellationToken.None
        );

        Assert.Equal(PrincipalId, result);
    }

    [Fact]
    public async Task ResolvePrincipalIdOrDefaultAsync_WhenTheActingClientIsDisabled_ReturnsNull()
    {
        var resolver = CreateActingClientResolver(CreateClient(isDisabled: true));

        var result = await resolver.ResolvePrincipalIdOrDefaultAsync(
            CreateOpenIdContext(),
            CreateUser(new Claim("sub", PrincipalId), new Claim("client_id", ClientId)),
            CreateStoreManagerWithoutPrincipal(),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task ResolvePrincipalIdOrDefaultAsync_WhenTheSubjectNamesNoPrincipal_ReturnsNull()
    {
        var resolver = CreateActingClientResolver(client: null);

        // The connection claim changes nothing: the subject of a session or a token is never looked up in a connection,
        // where the strict store manager would refuse the identity store.
        var result = await resolver.ResolvePrincipalIdOrDefaultAsync(
            CreateOpenIdContext(),
            CreateUser(
                new Claim("sub", PrincipalId),
                new Claim(ConnectionClaimTypes.Connection, ConnectionId)
            ),
            CreateStoreManagerWithoutPrincipal(),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    #endregion

    #region ResolvePrincipalIdAsync Tests

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenTheConnectionIdentityIsKnown_ReturnsItsPrincipalWithoutProvisioning()
    {
        var manager = CreateStrictMock<IStoreManager>();
        SetupIdentityStore(manager, Identity("principal-2"));
        var resolver = CreateIdentityResolver(manager);

        var result = await resolver.ResolvePrincipalIdAsync(
            CreateStrictMock<OpenIdContext>().Object,
            CreateConnectionIdentity(),
            CancellationToken.None
        );

        Assert.Equal("principal-2", result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("principal-2")]
    public async Task ResolvePrincipalIdAsync_WhenTheConnectionIdentityIsNew_ProvisionsItUnderItsPrincipal(
        string? linkedPrincipalId
    )
    {
        // The subject equals the identifier of an existing principal, which the resolver never looks up.
        const string subject = PrincipalId;
        var joinKey = new FederatedIdentityJoinKey("email", "user@example.com");
        var openIdContext = CreateTenantContext();
        var identity = CreateConnectionIdentity(subject);
        var manager = CreateStrictMock<IStoreManager>();
        var identityStore = SetupIdentityStore(manager, existing: null, subject);
        manager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var linkingPolicy = CreateStrictMock<IFederatedIdentityLinkingPolicy>();
        linkingPolicy
            .Setup(x =>
                x.ResolveLinkAsync(
                    openIdContext,
                    identity,
                    manager.Object,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new FederatedIdentityLinkDecision
                {
                    LinkedPrincipalId = linkedPrincipalId,
                    JoinKey = joinKey,
                }
            )
            .Verifiable();
        var crypto = CreateStrictMock<ICryptoService>();
        crypto
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns(GeneratedId)
            .Verifiable();
        PersistedFederatedPrincipal? addedPrincipal = null;
        if (linkedPrincipalId is null)
        {
            var principalStore = CreateStrictMock<IFederatedPrincipalStore>();
            manager
                .Setup(x => x.GetStore<IFederatedPrincipalStore>())
                .Returns(principalStore.Object)
                .Verifiable();
            principalStore
                .Setup(x =>
                    x.AddAsync(
                        It.IsAny<PersistedFederatedPrincipal>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .Callback(
                    (PersistedFederatedPrincipal principal, CancellationToken _) =>
                        addedPrincipal = principal
                )
                .Returns(ValueTask.CompletedTask)
                .Verifiable();
        }

        PersistedFederatedIdentity? addedIdentity = null;
        identityStore
            .Setup(x =>
                x.AddAsync(It.IsAny<PersistedFederatedIdentity>(), It.IsAny<CancellationToken>())
            )
            .Callback(
                (PersistedFederatedIdentity added, CancellationToken _) => addedIdentity = added
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var resolver = CreateIdentityResolver(manager, linkingPolicy, crypto);

        var result = await resolver.ResolvePrincipalIdAsync(
            openIdContext,
            identity,
            CancellationToken.None
        );

        var expectedPrincipalId = linkedPrincipalId ?? GeneratedId;
        Assert.Equal(expectedPrincipalId, result);
        Assert.Equal(linkedPrincipalId is null ? GeneratedId : null, addedPrincipal?.PrincipalId);
        Assert.NotNull(addedIdentity);
        Assert.Equal(TenantId, addedIdentity.TenantId);
        Assert.Equal(expectedPrincipalId, addedIdentity.PrincipalId);
        Assert.Equal(ConnectionId, addedIdentity.ConnectionId);
        Assert.Equal(Issuer, addedIdentity.Issuer);
        Assert.Equal(subject, addedIdentity.Subject);
        Assert.Equal(joinKey, addedIdentity.JoinKey);
    }

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenTheConnectionOfTheIdentityIsDisabled_Throws()
    {
        var resolver = CreateIdentityResolver();

        // The strict store manager factory throws when the resolver reaches a store.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await resolver.ResolvePrincipalIdAsync(
                CreateStrictMock<OpenIdContext>().Object,
                CreateConnectionIdentity(isEnabled: false),
                CancellationToken.None
            )
        );

        Assert.Contains(ConnectionId, exception.Message);
    }

    [Fact]
    public async Task ResolvePrincipalIdAsync_WhenTheConnectionIdentityHasNoSubject_Throws()
    {
        var resolver = CreateIdentityResolver();

        var exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await resolver.ResolvePrincipalIdAsync(
                CreateStrictMock<OpenIdContext>().Object,
                CreateConnectionIdentity(subject: string.Empty),
                CancellationToken.None
            )
        );

        Assert.Equal("identity.Subject", exception.ParamName);
    }

    #endregion
}
