// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Passwords;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

public sealed class LocalAccountInteractivePasswordConfirmerTests : BaseSignedInAccountTests
{
    private const string Password = "the current password";

    private Mock<IPasswordAttemptLimiter> MockPasswordAttemptLimiter { get; }
    private LocalAccountInteractivePasswordConfirmer Confirmer { get; }

    public LocalAccountInteractivePasswordConfirmerTests()
    {
        MockPasswordAttemptLimiter = CreateStrictMock<IPasswordAttemptLimiter>();
        Confirmer = new LocalAccountInteractivePasswordConfirmer(
            MockStoreManagerFactory.Object,
            AccountFinder,
            new LocalAccountCurrentPasswordVerifier(Catalog, MockPasswordAttemptLimiter.Object),
            MockAuditEventRecorder.Object
        );
    }

    private async ValueTask<bool> ConfirmAsync(CancellationToken cancellationToken)
    {
        using var password = Secret.Create(Password.AsSpan());
        return await Confirmer.ConfirmPasswordAsync(
            MockContext.Object,
            Principal,
            password,
            cancellationToken
        );
    }

    private void SetupVerification(
        LocalAccountSignInIdentifier identifier,
        PersistedLocalAccount? verified,
        bool isLimitReached = false
    )
    {
        MockPasswordAttemptLimiter
            .Setup(x =>
                x.IsLimitReachedAsync(
                    MockContext.Object,
                    Connection,
                    LocalAccountId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(isLimitReached)
            .Verifiable();
        LocalAccountStoreSetup.SetupVerification(
            MockLocalAccountStore,
            identifier,
            LocalAccountId,
            verified
        );
    }

    private void SetupFailure()
    {
        MockPasswordAttemptLimiter
            .Setup(x =>
                x.RecordFailureAsync(
                    MockContext.Object,
                    Connection,
                    LocalAccountId,
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordReauthenticationFailedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    "invalid_credentials",
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
    }

    #region ConfirmPasswordAsync Tests

    [Theory]
    [InlineData(UserName, Email)]
    [InlineData(null, Email)]
    public async Task ConfirmPasswordAsync_RightPassword_ClearsTheAttemptsAndAuditsIt(
        string? userName,
        string email
    )
    {
        var account = CreateAccount(email: email, userName: userName);
        SetupAccount(account);
        SetupTenantId();
        var identifier = new LocalAccountSignInIdentifier
        {
            ConnectionId = LocalAccountStoreSetup.ConnectionId,
            UserName = userName,
            Email = userName is null ? email : null,
        };
        SetupVerification(identifier, account);
        MockPasswordAttemptLimiter
            .Setup(x =>
                x.ResetAsync(
                    TenantId,
                    LocalAccountStoreSetup.ConnectionId,
                    LocalAccountId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupSaveChanges();
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordReauthenticatedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var isConfirmed = await ConfirmAsync(CancellationToken.None);

        Assert.True(isConfirmed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmPasswordAsync_WrongOrLimitedPassword_CountsAndAuditsTheFailure(
        bool isLimitReached
    )
    {
        var account = CreateAccount();
        SetupAccount(account);
        var identifier = new LocalAccountSignInIdentifier
        {
            ConnectionId = LocalAccountStoreSetup.ConnectionId,
            UserName = UserName,
        };
        SetupVerification(identifier, isLimitReached ? account : null, isLimitReached);
        SetupFailure();

        var isConfirmed = await ConfirmAsync(CancellationToken.None);

        Assert.False(isConfirmed);
    }

    [Fact]
    public async Task ConfirmPasswordAsync_DisabledAccount_ConfirmsNothing()
    {
        SetupAccount(CreateAccount(isEnabled: false));

        var isConfirmed = await ConfirmAsync(CancellationToken.None);

        Assert.False(isConfirmed);
    }

    [Fact]
    public async Task ConfirmPasswordAsync_NoAccount_ConfirmsNothing()
    {
        SetupAccount(account: null);

        var isConfirmed = await ConfirmAsync(CancellationToken.None);

        Assert.False(isConfirmed);
    }

    #endregion
}
