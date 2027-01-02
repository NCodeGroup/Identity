// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Management;
using NCode.Identity.OpenId.Accounts.Management.Contracts;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.GlobalDirectory;
using NCode.Identity.OpenId.Management;
using NCode.Identity.OpenId.Management.Endpoints.Clients;
using NCode.Identity.OpenId.Persistence;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Setup;

public sealed class CellSetupTests : IDisposable
{
    private const string TenantId = "cell-management";
    private const string CellName = "cell-eu-1";
    private const string PrincipalId = "principal-1";
    private const string Password = "a-root-password-of-15-or-more";
    private const string ConsoleClientId = "cell-console";
    private const string ConsoleJwks = """{"keys":[{"kty":"EC","crv":"P-256","x":"x","y":"y"}]}""";

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IInstanceSetupStore> MockInstanceSetupStore { get; }
    private Mock<IRoleAssignmentStore> MockRoleAssignmentStore { get; }
    private Mock<IConnectionStore> MockConnectionStore { get; }
    private Mock<ITenantResolver> MockTenantResolver { get; }
    private Mock<IServiceScopeFactory> MockServiceScopeFactory { get; }
    private Mock<IServiceScope> MockServiceScope { get; }
    private Mock<IServiceProvider> MockServiceProvider { get; }
    private Mock<ITenantProvisioner> MockTenantProvisioner { get; }
    private Mock<IAmbientTenantAccessor> MockAmbientTenantAccessor { get; }
    private Mock<ILocalAccountCreator> MockLocalAccountCreator { get; }
    private Mock<IClientCreator> MockClientCreator { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IPlatformTopology> MockPlatformTopology { get; }
    private Mock<IDisposable> MockUnscopedScope { get; }
    private Mock<IDisposable> MockTenantScope { get; }
    private Mock<ILogger<DefaultInstanceSetupService>> MockLogger { get; }
    private List<PersistedRoleAssignment> Assignments { get; } = [];
    private List<ClientCreationRequest> ClientRequests { get; } = [];
    private Mock<ITenantStore> MockTenantStore { get; }
    private Mock<IMediator> MockMediator { get; }
    private PersistedTenantSettings TenantSettings { get; } =
        new()
        {
            TenantId = TenantId,
            ConcurrencyToken = string.Empty,
            Value = JsonSerializer.Deserialize<JsonElement>("{}"),
        };

    public CellSetupTests()
    {
        MockStoreManagerFactory = MockRepository.Create<IStoreManagerFactory>();
        MockStoreManager = MockRepository.Create<IStoreManager>();
        MockInstanceSetupStore = MockRepository.Create<IInstanceSetupStore>();
        MockRoleAssignmentStore = MockRepository.Create<IRoleAssignmentStore>();
        MockConnectionStore = MockRepository.Create<IConnectionStore>();
        MockTenantResolver = MockRepository.Create<ITenantResolver>();
        MockServiceScopeFactory = MockRepository.Create<IServiceScopeFactory>();
        MockServiceScope = MockRepository.Create<IServiceScope>();
        MockServiceProvider = MockRepository.Create<IServiceProvider>();
        MockTenantProvisioner = MockRepository.Create<ITenantProvisioner>();
        MockAmbientTenantAccessor = MockRepository.Create<IAmbientTenantAccessor>();
        MockLocalAccountCreator = MockRepository.Create<ILocalAccountCreator>();
        MockClientCreator = MockRepository.Create<IClientCreator>();
        MockCryptoService = MockRepository.Create<ICryptoService>();
        MockTenantStore = MockRepository.Create<ITenantStore>();
        MockMediator = MockRepository.Create<IMediator>();
        MockPlatformTopology = MockRepository.Create<IPlatformTopology>();
        MockUnscopedScope = MockRepository.Create<IDisposable>();
        MockTenantScope = MockRepository.Create<IDisposable>();
        MockLogger = MockRepository.Create<ILogger<DefaultInstanceSetupService>>();
    }

    /// <inheritdoc />
    public void Dispose() => MockRepository.Verify();

    private DefaultInstanceSetupService CreateService(bool isControlPlane, bool hasManagementTenant)
    {
        MockPlatformTopology.Setup(x => x.IsControlPlaneCell).Returns(isControlPlane).Verifiable();
        MockPlatformTopology
            .Setup(x => x.HasManagementTenant)
            .Returns(hasManagementTenant)
            .Verifiable();

        // A workload cell without a management tenant refuses setup before it touches any collaborator.
        if (isControlPlane || hasManagementTenant)
            SetUpCollaborators();

        return new DefaultInstanceSetupService(
            MockStoreManagerFactory.Object,
            MockTenantResolver.Object,
            MockServiceScopeFactory.Object,
            MockAmbientTenantAccessor.Object,
            MockLocalAccountCreator.Object,
            MockClientCreator.Object,
            MockCryptoService.Object,
            MockPlatformTopology.Object,
            Options.Create(new CellOptions { Name = CellName, IsControlPlane = isControlPlane }),
            Options.Create(new SetupInstanceLinksOptions()),
            new FakeTimeProvider(),
            MockLogger.Object
        );
    }

    private void SetUpCollaborators()
    {
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IInstanceSetupStore>())
            .Returns(MockInstanceSetupStore.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IRoleAssignmentStore>())
            .Returns(MockRoleAssignmentStore.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IConnectionStore>())
            .Returns(MockConnectionStore.Object)
            .Verifiable();

        MockInstanceSetupStore
            .Setup(x => x.GetOrDefaultAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PersistedInstanceSetup
                {
                    Key = PersistedInstanceSetup.SingletonKey,
                    IsInitialized = false,
                    ConcurrencyToken = "token",
                }
            )
            .Verifiable();
        MockInstanceSetupStore
            .Setup(x =>
                x.UpdateAsync(It.IsAny<PersistedInstanceSetup>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockRoleAssignmentStore
            .Setup(x =>
                x.AddAsync(It.IsAny<PersistedRoleAssignment>(), It.IsAny<CancellationToken>())
            )
            .Callback<PersistedRoleAssignment, CancellationToken>(
                (assignment, _) => Assignments.Add(assignment)
            )
            .Returns(ValueTask.CompletedTask);
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns("assignment-1")
            .Verifiable();

        MockServiceScopeFactory
            .Setup(x => x.CreateScope())
            .Returns(MockServiceScope.Object)
            .Verifiable();
        MockServiceScope
            .Setup(x => x.ServiceProvider)
            .Returns(MockServiceProvider.Object)
            .Verifiable();
        MockServiceScope.Setup(x => x.Dispose()).Verifiable();
        MockServiceProvider
            .Setup(x => x.GetService(typeof(ITenantProvisioner)))
            .Returns(MockTenantProvisioner.Object)
            .Verifiable();
        MockTenantProvisioner
            .Setup(x => x.SeedAsync(TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PersistedTenantBuilder { TenantId = TenantId }.Build())
            .Verifiable();
        MockTenantResolver
            .Setup(x =>
                x.ResolveControlPlaneTenantAsync(
                    It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PersistedTenantBuilder
                {
                    TenantId = TenantId,
                    Issuer = "https://cell.example.test/",
                }.Build()
            )
            .Verifiable();
        MockAmbientTenantAccessor
            .Setup(x => x.BeginUnscoped(It.IsAny<string>()))
            .Returns(MockUnscopedScope.Object)
            .Verifiable();
        MockUnscopedScope.Setup(x => x.Dispose()).Verifiable();
        MockAmbientTenantAccessor
            .Setup(x => x.BeginScope(TenantId))
            .Returns(MockTenantScope.Object)
            .Verifiable();
        MockTenantScope.Setup(x => x.Dispose()).Verifiable();

        MockConnectionStore
            .Setup(x =>
                x.GetByNameOrDefaultAsync(ConnectionDefaults.Name, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new PersistedConnectionBuilder
                {
                    TenantId = TenantId,
                    ConnectionId = "local-connection-id",
                    Name = ConnectionDefaults.Name,
                    Strategy = ConnectionStrategyNames.Local,
                    Options = JsonSerializer.SerializeToElement(new { }),
                }.Build()
            )
            .Verifiable();
        MockLocalAccountCreator
            .Setup(x =>
                x.StageAsync(
                    MockStoreManager.Object,
                    It.IsAny<PersistedConnection>(),
                    It.IsAny<CreateLocalAccountRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new LocalAccountCreation
                {
                    PrincipalId = PrincipalId,
                    Account = new PersistedLocalAccount
                    {
                        TenantId = TenantId,
                        ConnectionId = "local-connection-id",
                        LocalAccountId = "account-1",
                        UserName = "admin",
                        DisplayName = "admin",
                        Email = null,
                        EmailVerified = false,
                        IsEnabled = true,
                        Claims = [],
                        ConcurrencyToken = string.Empty,
                    },
                }
            )
            .Verifiable();
        MockClientCreator
            .Setup(x =>
                x.StageAsync(
                    MockStoreManager.Object,
                    It.IsAny<ClientCreationRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<IStoreManager, ClientCreationRequest, CancellationToken>(
                (_, request, _) => ClientRequests.Add(request)
            )
            .ReturnsAsync(
                ClientCreation.Staged(
                    new PersistedClient
                    {
                        TenantId = TenantId,
                        ClientId = ConsoleClientId,
                        ConcurrencyToken = string.Empty,
                        IsDisabled = false,
                        Settings = new PersistedClientSettings
                        {
                            TenantId = TenantId,
                            ClientId = ConsoleClientId,
                            ConcurrencyToken = string.Empty,
                            Value = JsonSerializer.SerializeToElement(new { }),
                        },
                        Secrets = new PersistedClientSecrets
                        {
                            TenantId = TenantId,
                            ClientId = ConsoleClientId,
                            ConcurrencyToken = string.Empty,
                            Value = [],
                        },
                    }
                )
            )
            .Verifiable();

        MockStoreManager
            .Setup(x => x.GetStore<ITenantStore>())
            .Returns(MockTenantStore.Object)
            .Verifiable();
        MockTenantStore
            .Setup(x => x.GetSettingsAsync(TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TenantSettings)
            .Verifiable();
        MockTenantStore
            .Setup(x => x.UpdateSettingsAsync(TenantSettings, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockServiceProvider
            .Setup(x => x.GetService(typeof(IMediator)))
            .Returns(MockMediator.Object)
            .Verifiable();
        MockMediator
            .Setup(x =>
                x.SendAsync(It.IsAny<TenantChangedCommand>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        MockLogger.Setup(x => x.IsEnabled(LogLevel.Information)).Returns(true).Verifiable();
#pragma warning disable CA1873 // The arguments are matchers of a mock setup, not log arguments.
        MockLogger
            .Setup(x =>
                x.Log(
                    LogLevel.Information,
                    It.IsAny<EventId>(),
                    It.IsAny<It.IsAnyType>(),
                    It.IsAny<Exception?>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                )
            )
#pragma warning restore CA1873
            .Verifiable();
    }

    private static InstanceSetupRequest CreateRequest() =>
        new()
        {
            Root = new SetupRootOptions { UserName = "admin", Password = Password },
            ManagementConsole = new SetupManagementConsoleOptions
            {
                ClientId = ConsoleClientId,
                BaseUrl = "https://cell-console.example.test/",
                Jwks = ConsoleJwks,
            },
        };

    [Fact]
    public async Task SetUpAsync_InACellWithAManagementTenant_GrantsCellAdminAtTheCellNode()
    {
        var service = CreateService(isControlPlane: false, hasManagementTenant: true);

        var result = await service.SetUpAsync(CreateRequest(), CancellationToken.None);

        Assert.True(result.Succeeded);
        var assignment = Assert.Single(Assignments);
        Assert.Equal(BuiltInRoles.CellAdmin, assignment.RoleName);
        Assert.Equal(OpenIdResourceTypes.Cell, assignment.ResourceType);
        Assert.Equal(CellName, assignment.ResourceId);
        Assert.Equal(PrincipalId, assignment.PrincipalId);
        Assert.DoesNotContain(Assignments, item => item.RoleName == BuiltInRoles.GlobalAdmin);
    }

    [Fact]
    public async Task SetUpAsync_InACellWithAManagementTenant_RequiresASecondFactorThere()
    {
        var service = CreateService(isControlPlane: false, hasManagementTenant: true);

        var result = await service.SetUpAsync(CreateRequest(), CancellationToken.None);

        Assert.True(result.Succeeded);
        var required = TenantSettings.Value.GetProperty(OpenIdSettingNames.MfaRequired);
        Assert.True(required.GetBoolean());
        MockTenantStore.Verify(
            x => x.UpdateSettingsAsync(TenantSettings, It.IsAny<CancellationToken>()),
            Times.Once()
        );
    }

    [Fact]
    public async Task SetUpAsync_InACellWithAManagementTenant_ComputesTheSecurityPageFromItsIssuer()
    {
        var service = CreateService(isControlPlane: false, hasManagementTenant: true);

        var result = await service.SetUpAsync(CreateRequest(), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("https://cell.example.test/account/security", result.Root.SecurityUrl);
    }

    [Fact]
    public async Task SetUpAsync_InACellWithAManagementTenant_RegistersTheCellConsoleClient()
    {
        var service = CreateService(isControlPlane: false, hasManagementTenant: true);

        var result = await service.SetUpAsync(CreateRequest(), CancellationToken.None);

        Assert.True(result.Succeeded);
        var request = Assert.Single(ClientRequests);
        Assert.Equal(ConsoleClientId, request.ClientId);
        Assert.Equal(TenantId, request.TenantId);
        Assert.Equal(ConsoleClientId, result.Root.ManagementConsoleClientId);
    }

    [Fact]
    public async Task SetUpAsync_InTheControlPlaneCell_GrantsGlobalAdminAtThePlatformNode()
    {
        var service = CreateService(isControlPlane: true, hasManagementTenant: false);

        var result = await service.SetUpAsync(CreateRequest(), CancellationToken.None);

        Assert.True(result.Succeeded);
        var assignment = Assert.Single(Assignments);
        Assert.Equal(BuiltInRoles.GlobalAdmin, assignment.RoleName);
        Assert.Equal(OpenIdResourceTypes.Platform, assignment.ResourceType);
    }

    [Fact]
    public async Task SetUpAsync_InAWorkloadCellWithoutAManagementTenant_IsRefused()
    {
        var service = CreateService(isControlPlane: false, hasManagementTenant: false);

        var result = await service.SetUpAsync(CreateRequest(), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(404, result.Error.StatusCode);
        Assert.Empty(Assignments);
        Assert.Empty(ClientRequests);
    }
}
