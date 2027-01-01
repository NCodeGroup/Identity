// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.Authentication.EmailCodes;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

public class LocalAccountEmailCodeSecondFactorTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string PrincipalId = "principal-1";
    private const string LocalAccountId = "account-1";
    private const string UserName = "user";
    private const string Email = "user@example.com";
    private const string FlowId = "flow-1";
    private const string Code = "123456";

    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IFederatedIdentityStore> MockFederatedIdentityStore { get; }
    private Mock<ILocalAccountStore> MockLocalAccountStore { get; }
    private Mock<ILocalAccountEmailCodes> MockEmailCodes { get; }
    private Mock<OpenIdContext> MockContext { get; }
    private Mock<IAuditEventRecorder> MockAuditEventRecorder { get; }
    private Mock<IConnectionResolver> MockConnectionResolver { get; }
    private ResolvedConnection Connection { get; }
    private LocalAccountEmailCodeSecondFactor Factor { get; }

    public LocalAccountEmailCodeSecondFactorTests()
    {
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockStoreManager = CreateStrictMock<IStoreManager>();
        MockFederatedIdentityStore = CreateStrictMock<IFederatedIdentityStore>();
        MockLocalAccountStore = CreateStrictMock<ILocalAccountStore>();
        MockEmailCodes = CreateStrictMock<ILocalAccountEmailCodes>();
        MockContext = CreateStrictMock<OpenIdContext>();
        MockAuditEventRecorder = CreateStrictMock<IAuditEventRecorder>();
        MockConnectionResolver = CreateStrictMock<IConnectionResolver>();
        Connection = LocalAccountStoreSetup.CreateConnection(
            TenantId,
            CreateStrictMock<IReadOnlySettingCollection>().Object
        );
        var catalog = LocalAccountStoreSetup.CreateCatalog(MockLocalAccountStore);
        Factor = new LocalAccountEmailCodeSecondFactor(
            MockStoreManagerFactory.Object,
            new LocalAccountSignedInAccountFinder(
                MockStoreManagerFactory.Object,
                MockConnectionResolver.Object,
                catalog
            ),
            catalog,
            MockEmailCodes.Object,
            MockAuditEventRecorder.Object
        );
    }

    #region Scaffolding

    private static ClaimsPrincipal Principal { get; } = new(new ClaimsIdentity("test"));

    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();

    private void SetupSubjectId() =>
        MockContext.Setup(x => x.GetSubjectId(Principal)).Returns(PrincipalId).Verifiable();

    private void SetupAccount(PersistedLocalAccount account)
    {
        SetupSubjectId();
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IFederatedIdentityStore>())
            .Returns(MockFederatedIdentityStore.Object)
            .Verifiable();
        MockFederatedIdentityStore
            .Setup(x => x.GetByPrincipalAsync(PrincipalId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([LocalIdentity()])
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

    private void SetupRecordedFailure(string errorCode) =>
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorFailedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    AuditCredentialFactors.EmailCode,
                    errorCode,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupRecordedSuccess() =>
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorVerifiedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    AuditCredentialFactors.EmailCode
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupSuccessfulVerification()
    {
        SetupAccount(Account());
        SetupVerify(LocalAccountId);
        SetupRecordedSuccess();
        SetupConsume(consumed: true);
        MockLocalAccountStore
            .Setup(x =>
                x.UpdateAsync(
                    It.Is<PersistedLocalAccount>(a => a.EmailVerified),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
    }

    private void SetupConsume(bool consumed) =>
        MockEmailCodes
            .Setup(x =>
                x.ConsumeAsync(
                    MockContext.Object,
                    new EmailCodeFlow(EmailCodePurposes.SignIn, FlowId),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(consumed)
            .Verifiable();

    private void SetupVerify(string? localAccountId, string email = Email) =>
        MockEmailCodes
            .Setup(x =>
                x.VerifyAsync(
                    MockContext.Object,
                    new EmailCodeFlow(EmailCodePurposes.SignIn, FlowId),
                    It.Is<Secret<char>>(s => SecretArguments.Reveals(s, Code)),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                localAccountId is null
                    ? null
                    : new EmailCodeMatch(LocalAccountStoreSetup.ConnectionId, localAccountId, email)
            )
            .Verifiable();

    private static PersistedLocalAccount Account(
        string? email = Email,
        bool emailVerified = false
    ) =>
        new()
        {
            TenantId = TenantId,
            ConnectionId = LocalAccountStoreSetup.ConnectionId,
            LocalAccountId = LocalAccountId,
            UserName = UserName,
            DisplayName = "Display Name",
            Email = email,
            EmailVerified = emailVerified,
            IsEnabled = true,
            Claims = [],
            ConcurrencyToken = string.Empty,
        };

    private static PersistedFederatedIdentity LocalIdentity() =>
        new()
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

    #endregion

    #region GetDisplayName Tests

    [Fact]
    public void GetDisplayName_Always_ReturnsTheEmailCodeOption()
    {
        Assert.Equal("EmailCodeOption", Factor.GetDisplayName(Locale));
    }

    #endregion

    #region Properties Tests

    [Fact]
    public void Properties_Always_DescribeTheEmailCodeKind()
    {
        Assert.Equal(SecondFactorKinds.EmailCode, Factor.Kind);
        Assert.Equal(3, Factor.Order);
        Assert.False(Factor.RequiresScript);
        Assert.False(Factor.IsStandalone);
        Assert.False(Factor.RaisesAuthenticationContext);
    }

    #endregion

    #region IsEnabled Tests

    [Fact]
    public void IsEnabled_Always_IsTrue()
    {
        var isEnabled = Factor.IsEnabled(Connection);

        Assert.True(isEnabled);
    }

    #endregion

    #region GetStateAsync Tests

    [Fact]
    public async Task GetStateAsync_ForAnAccountWithAnAddress_CanComplete()
    {
        SetupAccount(Account());

        var state = await Factor.GetStateAsync(
            MockContext.Object,
            Connection,
            Principal,
            CancellationToken.None
        );

        Assert.False(state.HoldsCredential);
        Assert.True(state.CanComplete);
    }

    [Fact]
    public async Task GetStateAsync_ForAnAccountWithoutAnAddress_CannotComplete()
    {
        SetupAccount(Account(email: null));

        var state = await Factor.GetStateAsync(
            MockContext.Object,
            Connection,
            Principal,
            CancellationToken.None
        );

        Assert.False(state.HoldsCredential);
        Assert.False(state.CanComplete);
    }

    #endregion

    #region BeginAsync Tests

    [Fact]
    public async Task BeginAsync_WithoutAnAddress_RefusesNoEmail()
    {
        SetupAccount(Account(email: null));
        SetupRecordedFailure(InteractiveEmailCodeErrors.NoEmail);

        var result = await Factor.BeginAsync(
            MockContext.Object,
            Connection,
            Principal,
            Locale,
            CancellationToken.None
        );

        Assert.False(result.IsAccepted);
        Assert.Equal(InteractiveEmailCodeErrors.NoEmail, result.Error);
    }

    [Fact]
    public async Task BeginAsync_WithoutAnAddress_RecordsTheFailure()
    {
        SetupAccount(Account(email: null));
        SetupRecordedFailure(InteractiveEmailCodeErrors.NoEmail);

        await Factor.BeginAsync(
            MockContext.Object,
            Connection,
            Principal,
            Locale,
            CancellationToken.None
        );

        MockAuditEventRecorder.Verify(
            x =>
                x.RecordSecondFactorFailedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    AuditCredentialFactors.EmailCode,
                    InteractiveEmailCodeErrors.NoEmail,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        MockAuditEventRecorder.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task BeginAsync_PastTheHourlyLimit_RecordsTooManyCodes()
    {
        var account = Account();
        SetupAccount(account);
        MockEmailCodes
            .Setup(x =>
                x.SendAsync(
                    MockContext.Object,
                    EmailCodePurposes.SignIn,
                    account,
                    Locale,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((string?)null)
            .Verifiable();
        SetupRecordedFailure(InteractiveEmailCodeErrors.TooManyCodes);

        var result = await Factor.BeginAsync(
            MockContext.Object,
            Connection,
            Principal,
            Locale,
            CancellationToken.None
        );

        Assert.False(result.IsAccepted);
        Assert.Equal(InteractiveEmailCodeErrors.TooManyCodes, result.Error);
        MockAuditEventRecorder.Verify(
            x =>
                x.RecordSecondFactorFailedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    AuditCredentialFactors.EmailCode,
                    InteractiveEmailCodeErrors.TooManyCodes,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        MockAuditEventRecorder.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task BeginAsync_ForAnUnverifiedAddress_SendsACode()
    {
        var account = Account();
        SetupAccount(account);
        MockEmailCodes
            .Setup(x =>
                x.SendAsync(
                    MockContext.Object,
                    EmailCodePurposes.SignIn,
                    account,
                    Locale,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(FlowId)
            .Verifiable();

        var result = await Factor.BeginAsync(
            MockContext.Object,
            Connection,
            Principal,
            Locale,
            CancellationToken.None
        );

        Assert.True(result.IsAccepted);
        Assert.Equal(FlowId, result.FlowId);
        Assert.True(result.IsDelivered);
    }

    #endregion

    #region CompleteAsync Tests

    [Fact]
    public async Task CompleteAsync_WithAWrongCode_RefusesInvalidCode()
    {
        SetupAccount(Account());
        SetupVerify(null);
        SetupRecordedFailure(InteractiveEmailCodeErrors.InvalidCode);

        using var code = Secret.Create(Code.AsSpan());
        var result = await Factor.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            FlowId,
            code,
            CancellationToken.None
        );

        Assert.False(result.IsAccepted);
        Assert.Equal(InteractiveEmailCodeErrors.InvalidCode, result.Error);
    }

    [Fact]
    public async Task CompleteAsync_WithAWrongCode_RecordsInvalidCode()
    {
        SetupAccount(Account());
        SetupVerify(null);
        SetupRecordedFailure(InteractiveEmailCodeErrors.InvalidCode);

        using var code = Secret.Create(Code.AsSpan());
        await Factor.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            FlowId,
            code,
            CancellationToken.None
        );

        MockAuditEventRecorder.Verify(
            x =>
                x.RecordSecondFactorFailedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    AuditCredentialFactors.EmailCode,
                    InteractiveEmailCodeErrors.InvalidCode,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        MockAuditEventRecorder.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CompleteAsync_WhenAnotherRequestTookTheCode_RefusesAndCreatesNoSession()
    {
        var account = Account();
        SetupAccount(account);
        SetupVerify(LocalAccountId);
        SetupConsume(consumed: false);
        SetupRecordedFailure(InteractiveEmailCodeErrors.InvalidCode);

        using var code = Secret.Create(Code.AsSpan());
        var result = await Factor.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            FlowId,
            code,
            CancellationToken.None
        );

        Assert.False(result.IsAccepted);
        Assert.Equal(InteractiveEmailCodeErrors.InvalidCode, result.Error);
        Assert.False(account.EmailVerified);
        MockLocalAccountStore.Verify(
            x => x.UpdateAsync(It.IsAny<PersistedLocalAccount>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        MockStoreManager.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task CompleteAsync_WhenTheAddressChangedSinceTheCodeWasSent_RefusesAndCreatesNoSession()
    {
        var account = Account();
        SetupAccount(account);
        SetupVerify(LocalAccountId, email: "old@example.com");
        SetupRecordedFailure(InteractiveEmailCodeErrors.InvalidCode);

        using var code = Secret.Create(Code.AsSpan());
        var result = await Factor.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            FlowId,
            code,
            CancellationToken.None
        );

        Assert.False(result.IsAccepted);
        Assert.Equal(InteractiveEmailCodeErrors.InvalidCode, result.Error);
        Assert.False(account.EmailVerified);
        MockEmailCodes.Verify(
            x =>
                x.ConsumeAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<EmailCodeFlow>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        MockLocalAccountStore.Verify(
            x => x.UpdateAsync(It.IsAny<PersistedLocalAccount>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        MockStoreManager.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task CompleteAsync_WithTheCode_AcceptsTheOneTimePasswordMethods()
    {
        SetupSuccessfulVerification();

        using var code = Secret.Create(Code.AsSpan());
        var result = await Factor.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            FlowId,
            code,
            CancellationToken.None
        );

        Assert.True(result.IsAccepted);
        Assert.Equal(
            [
                OpenIdProtocol.AuthenticationMethods.OneTimePassword,
                OpenIdProtocol.AuthenticationMethods.MultiFactorAuthentication,
            ],
            result.AuthenticationMethods
        );
    }

    [Fact]
    public async Task CompleteAsync_WithTheCode_RecordsTheSecondFactor()
    {
        SetupSuccessfulVerification();

        using var code = Secret.Create(Code.AsSpan());
        await Factor.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            FlowId,
            code,
            CancellationToken.None
        );

        MockAuditEventRecorder.Verify(
            x =>
                x.RecordSecondFactorVerifiedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    AuditCredentialFactors.EmailCode
                ),
            Times.Once
        );
        MockAuditEventRecorder.VerifyNoOtherCalls();
    }

    #endregion
}
