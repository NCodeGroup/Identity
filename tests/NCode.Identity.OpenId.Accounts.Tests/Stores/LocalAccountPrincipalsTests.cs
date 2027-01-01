// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Stores;

public sealed class LocalAccountPrincipalsTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    public void Dispose()
    {
        MockRepository.Verify();
    }

    #region StageAsync Tests

    [Fact]
    public async Task StageAsync_WithALocalAccount_StagesThePrincipalUnderTheIdentityASignInResolves()
    {
        var account = new PersistedLocalAccount
        {
            TenantId = "tenant-1",
            ConnectionId = "connection-1",
            LocalAccountId = "account-1",
            UserName = "alice",
            DisplayName = "alice",
            Email = null,
            EmailVerified = false,
            IsEnabled = true,
            Claims = [],
            ConcurrencyToken = string.Empty,
        };
        var principal = new PersistedFederatedPrincipal
        {
            TenantId = "tenant-1",
            PrincipalId = "principal-1",
            ConcurrencyToken = string.Empty,
        };

        PersistedFederatedPrincipal? stagedPrincipal = null;
        var mockPrincipalStore = MockRepository.Create<IFederatedPrincipalStore>();
        mockPrincipalStore
            .Setup(x =>
                x.AddAsync(It.IsAny<PersistedFederatedPrincipal>(), It.IsAny<CancellationToken>())
            )
            .Callback<PersistedFederatedPrincipal, CancellationToken>(
                (value, _) => stagedPrincipal = value
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        PersistedFederatedIdentity? stagedIdentity = null;
        var mockIdentityStore = MockRepository.Create<IFederatedIdentityStore>();
        mockIdentityStore
            .Setup(x =>
                x.AddAsync(It.IsAny<PersistedFederatedIdentity>(), It.IsAny<CancellationToken>())
            )
            .Callback<PersistedFederatedIdentity, CancellationToken>(
                (value, _) => stagedIdentity = value
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var mockStoreManager = MockRepository.Create<IStoreManager>();
        mockStoreManager
            .Setup(x => x.GetStore<IFederatedPrincipalStore>())
            .Returns(mockPrincipalStore.Object)
            .Verifiable();
        mockStoreManager
            .Setup(x => x.GetStore<IFederatedIdentityStore>())
            .Returns(mockIdentityStore.Object)
            .Verifiable();

        await LocalAccountPrincipals.StageAsync(
            mockStoreManager.Object,
            account,
            principal,
            "identity-1",
            CancellationToken.None
        );

        Assert.Same(principal, stagedPrincipal);
        Assert.NotNull(stagedIdentity);
        Assert.Equal("tenant-1", stagedIdentity.TenantId);
        Assert.Equal("identity-1", stagedIdentity.FederatedIdentityId);
        Assert.Equal("principal-1", stagedIdentity.PrincipalId);
        Assert.Equal("connection-1", stagedIdentity.ConnectionId);
        Assert.Null(stagedIdentity.Issuer);
        Assert.Equal("account-1", stagedIdentity.Subject);
        Assert.Null(stagedIdentity.JoinKey);
    }

    #endregion
}
