// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

// The signed-in end user of a local connection, the account behind them and the stores that hold it, which the tests of
// the interactive seams over local accounts share.
public abstract class BaseSignedInAccountTests : BaseTests
{
    protected const string TenantId = "tenant-1";
    protected const string PrincipalId = "principal-1";
    protected const string LocalAccountId = "account-1";
    protected const string UserName = "user";
    protected const string Email = "user@example.com";

    protected static ClaimsPrincipal Principal { get; } = new(new ClaimsIdentity("test"));

    protected Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    protected Mock<IStoreManager> MockStoreManager { get; }
    protected Mock<IFederatedIdentityStore> MockFederatedIdentityStore { get; }
    protected Mock<ILocalAccountStore> MockLocalAccountStore { get; }
    protected Mock<ILocalAccountCredentialStore> MockCredentialStore { get; }
    protected Mock<IReadOnlySettingCollection> MockSettings { get; }
    protected Mock<OpenIdContext> MockContext { get; }
    protected Mock<OpenIdTenant> MockTenant { get; }
    protected Mock<IAuditEventRecorder> MockAuditEventRecorder { get; }
    protected Mock<IConnectionResolver> MockConnectionResolver { get; }
    protected ResolvedConnection Connection { get; }
    protected LocalAccountStoreCatalog Catalog { get; }
    private protected LocalAccountSignedInAccountFinder AccountFinder { get; }

    protected BaseSignedInAccountTests()
    {
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockStoreManager = CreateStrictMock<IStoreManager>();
        MockFederatedIdentityStore = CreateStrictMock<IFederatedIdentityStore>();
        MockLocalAccountStore = CreateStrictMock<ILocalAccountStore>();
        MockCredentialStore = CreateStrictMock<ILocalAccountCredentialStore>();
        MockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        MockContext = CreateStrictMock<OpenIdContext>();
        MockTenant = CreateStrictMock<OpenIdTenant>();
        MockAuditEventRecorder = CreateStrictMock<IAuditEventRecorder>();
        MockConnectionResolver = CreateStrictMock<IConnectionResolver>();
        Connection = LocalAccountStoreSetup.CreateConnection(TenantId, MockSettings.Object);
        Catalog = LocalAccountStoreSetup.CreateCatalog(MockLocalAccountStore, MockCredentialStore);
        AccountFinder = CreateAccountFinder(Catalog);
    }

    private protected LocalAccountSignedInAccountFinder CreateAccountFinder(
        LocalAccountStoreCatalog catalog
    ) => new(MockStoreManagerFactory.Object, MockConnectionResolver.Object, catalog);

    protected static PersistedLocalAccount CreateAccount(
        bool isEnabled = true,
        string? email = Email,
        string? userName = UserName
    ) =>
        new()
        {
            TenantId = TenantId,
            ConnectionId = LocalAccountStoreSetup.ConnectionId,
            LocalAccountId = LocalAccountId,
            UserName = userName,
            DisplayName = "Display Name",
            Email = email,
            EmailVerified = true,
            IsEnabled = isEnabled,
            Claims = [],
            ConcurrencyToken = string.Empty,
        };

    protected void SetupStoreManager()
    {
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
    }

    // Signs the end user in to the given account of the connection, or to none.
    protected void SetupAccount(PersistedLocalAccount? account)
    {
        SetupStoreManager();
        MockContext.Setup(x => x.GetSubjectId(Principal)).Returns(PrincipalId).Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IFederatedIdentityStore>())
            .Returns(MockFederatedIdentityStore.Object)
            .Verifiable();
        var identity = new PersistedFederatedIdentity
        {
            TenantId = TenantId,
            FederatedIdentityId = "fed-1",
            PrincipalId = PrincipalId,
            ConnectionId = LocalAccountStoreSetup.ConnectionId,
            Issuer = null,
            Subject = LocalAccountId,
            JoinKey = null,
            ConcurrencyToken = string.Empty,
        };
        MockFederatedIdentityStore
            .Setup(x => x.GetByPrincipalAsync(PrincipalId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([identity])
            .Verifiable();
        MockConnectionResolver
            .Setup(x =>
                x.GetByIdOrDefaultAsync(
                    MockContext.Object,
                    LocalAccountStoreSetup.ConnectionId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Connection)
            .Verifiable();
        MockLocalAccountStore
            .Setup(x => x.GetByIdOrDefaultAsync(LocalAccountId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(account)
            .Verifiable();
    }

    protected void SetupTenantId()
    {
        MockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
    }

    // The tenant's branding names it, or leaves its name empty.
    protected void SetupBranding(string displayName)
    {
        var mockProvider = CreateStrictMock<IReadOnlySettingCollectionProvider>();
        mockProvider.SetupGet(x => x.Collection).Returns(MockSettings.Object).Verifiable();
        MockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockSettings
            .Setup(x => x.GetValue(InteractiveSettingKeys.BrandingDisplayName))
            .Returns(displayName)
            .Verifiable();
    }

    protected void SetupSaveChanges() =>
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
}
