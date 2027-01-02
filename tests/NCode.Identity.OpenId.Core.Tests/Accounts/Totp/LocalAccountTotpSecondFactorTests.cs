// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.Authentication.Totp;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Totp;

public sealed class LocalAccountTotpSecondFactorTests : BaseSignedInAccountTests
{
    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();

    private FakeLogger<LocalAccountTotpSecondFactor> Logger { get; } = new();
    private LocalAccountTotpSecondFactor Factor { get; }

    public LocalAccountTotpSecondFactorTests()
    {
        Factor = CreateFactor(AccountFinder);
    }

    private LocalAccountTotpSecondFactor CreateFactor(
        LocalAccountSignedInAccountFinder accountFinder
    ) =>
        new(
            MockStoreManagerFactory.Object,
            accountFinder,
            TotpTestData.CreateSerializer(),
            MockAuditEventRecorder.Object,
            new FakeTimeProvider(TotpTestData.Now),
            Logger
        );

    private void SetupEnabled(bool isEnabled = true) =>
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TotpEnabled))
            .Returns(isEnabled)
            .Verifiable();

    private void SetupCredentials(params PersistedLocalAccountCredential[] credentials)
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() => credentials);
    }

    private void SetupUpdate(PersistedLocalAccountCredential credential) =>
        MockCredentialStore
            .Setup(x => x.UpdateAsync(credential, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupFailureRecorded(string error) =>
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorFailedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    AuditCredentialFactors.Totp,
                    error,
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupSuccessRecorded() =>
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorVerifiedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    AuditCredentialFactors.Totp
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private ValueTask<InteractiveSecondFactorState> GetStateAsync(
        CancellationToken cancellationToken
    ) => Factor.GetStateAsync(MockContext.Object, Connection, Principal, cancellationToken);

    private async ValueTask<InteractiveSecondFactorCompleteResult> CompleteAsync(
        string code,
        CancellationToken cancellationToken
    )
    {
        using var response = Secret.Create(code.AsSpan());
        return await Factor.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            "totp",
            response,
            cancellationToken
        );
    }

    #region Kind Property Tests

    [Fact]
    public void Kind_Always_IsTotp()
    {
        Assert.Equal(SecondFactorKinds.Totp, Factor.Kind);
    }

    #endregion

    #region Order Property Tests

    [Fact]
    public void Order_Always_IsSecond()
    {
        Assert.Equal(2, Factor.Order);
    }

    #endregion

    #region RequiresScript Property Tests

    [Fact]
    public void RequiresScript_Always_IsFalse()
    {
        Assert.False(Factor.RequiresScript);
    }

    #endregion

    #region IsStandalone Property Tests

    [Fact]
    public void IsStandalone_Always_IsTrue()
    {
        Assert.True(Factor.IsStandalone);
    }

    #endregion

    #region RaisesAuthenticationContext Property Tests

    [Fact]
    public void RaisesAuthenticationContext_Always_IsTrue()
    {
        Assert.True(Factor.RaisesAuthenticationContext);
    }

    #endregion

    #region AuthenticationMethods Property Tests

    [Fact]
    public void AuthenticationMethods_Always_AreOtpAndMfa()
    {
        Assert.Equal(
            [
                OpenIdProtocol.AuthenticationMethods.OneTimePassword,
                OpenIdProtocol.AuthenticationMethods.MultiFactorAuthentication,
            ],
            Factor.AuthenticationMethods
        );
    }

    #endregion

    #region GetScriptOptionsOrDefaultAsync Tests

    [Fact]
    public async Task GetScriptOptionsOrDefaultAsync_Always_ReturnsNull()
    {
        var options = await Factor.GetScriptOptionsOrDefaultAsync(
            MockContext.Object,
            Connection,
            Principal,
            "flow",
            CancellationToken.None
        );

        Assert.Null(options);
    }

    #endregion

    #region GetDisplayName Tests

    [Fact]
    public void GetDisplayName_Locale_ReturnsItsWording()
    {
        var displayName = Factor.GetDisplayName(Locale);

        Assert.Equal("AuthenticatorAppOption", displayName);
    }

    #endregion

    #region GetStateAsync Tests

    [Fact]
    public async Task GetStateAsync_KindIsOff_HoldsNothing()
    {
        SetupEnabled(isEnabled: false);

        var state = await GetStateAsync(CancellationToken.None);

        Assert.Same(InteractiveSecondFactorState.None, state);
    }

    [Fact]
    public async Task GetStateAsync_CredentialOfAnotherKind_HoldsNothing()
    {
        SetupCredentials(TotpTestData.CreateCredential(kind: "recovery_code"));

        var state = await GetStateAsync(CancellationToken.None);

        Assert.Same(InteractiveSecondFactorState.None, state);
    }

    [Fact]
    public async Task GetStateAsync_DisabledAccount_HoldsNothing()
    {
        SetupEnabled();
        SetupAccount(CreateAccount(isEnabled: false));

        var state = await GetStateAsync(CancellationToken.None);

        Assert.Same(InteractiveSecondFactorState.None, state);
    }

    [Fact]
    public async Task GetStateAsync_StoreWithoutCredentials_HoldsNothing()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        var factor = CreateFactor(
            CreateAccountFinder(LocalAccountStoreSetup.CreateCatalog(MockLocalAccountStore))
        );

        var state = await factor.GetStateAsync(
            MockContext.Object,
            Connection,
            Principal,
            CancellationToken.None
        );

        Assert.Same(InteractiveSecondFactorState.None, state);
    }

    [Theory]
    [InlineData(99, true)]
    [InlineData(100, false)]
    public async Task GetStateAsync_Authenticator_CompletesUnlessItIsSuspended(
        int failureCount,
        bool canComplete
    )
    {
        SetupCredentials(TotpTestData.CreateCredential(failureCount: failureCount));

        var state = await GetStateAsync(CancellationToken.None);

        Assert.True(state.HoldsCredential);
        Assert.Equal(canComplete, state.CanComplete);
    }

    #endregion

    #region BeginAsync Tests

    [Theory]
    [InlineData(0, null)]
    [InlineData(100, InteractiveSecondFactorErrors.Unavailable)]
    public async Task BeginAsync_Authenticator_BeginsUnlessItIsSuspended(
        int failureCount,
        string? expectedError
    )
    {
        SetupCredentials(TotpTestData.CreateCredential(failureCount: failureCount));

        var result = await Factor.BeginAsync(
            MockContext.Object,
            Connection,
            Principal,
            Locale,
            CancellationToken.None
        );

        Assert.Equal(expectedError, result.Error);
        Assert.False(result.IsDelivered);
        Assert.Equal(expectedError is null, !string.IsNullOrEmpty(result.FlowId));
    }

    #endregion

    #region CompleteAsync Tests

    [Fact]
    public async Task CompleteAsync_RightCode_SpendsItsStepAndClearsTheFailures()
    {
        var credential = TotpTestData.CreateCredential(failureCount: 7);
        SetupCredentials(credential);
        MockCredentialStore.SetupReveal("credential-1", TotpTestData.Secret);
        SetupUpdate(credential);
        SetupSaveChanges();
        SetupSuccessRecorded();

        var result = await CompleteAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep),
            CancellationToken.None
        );

        Assert.True(result.IsAccepted);
        Assert.Equal(["otp", "mfa"], result.AuthenticationMethods);
        Assert.Equal(TotpTestData.CurrentStep, TotpTestData.ReadLastAcceptedStep(credential));
        Assert.Equal(TotpTestData.Now, credential.LastUsedWhen);
        Assert.Equal(0, credential.FailureCount);
    }

    [Fact]
    public async Task CompleteAsync_ReplayedCode_CountsAFailure()
    {
        var credential = TotpTestData.CreateCredential(lastAcceptedStep: TotpTestData.CurrentStep);
        SetupCredentials(credential);
        MockCredentialStore.SetupReveal("credential-1", TotpTestData.Secret);
        SetupUpdate(credential);
        SetupSaveChanges();
        SetupFailureRecorded(InteractiveSecondFactorErrors.InvalidCode);

        var result = await CompleteAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep),
            CancellationToken.None
        );

        Assert.Equal(InteractiveSecondFactorErrors.InvalidCode, result.Error);
        Assert.Equal(1, credential.FailureCount);
        Assert.Null(credential.LastUsedWhen);
    }

    [Fact]
    public async Task CompleteAsync_WrongCode_CountsAFailureOfEachAuthenticatorItWasJudgedAgainst()
    {
        var first = TotpTestData.CreateCredential("credential-1");
        var suspended = TotpTestData.CreateCredential("credential-2", failureCount: 100);
        var third = TotpTestData.CreateCredential("credential-3", failureCount: 4);
        SetupCredentials(first, suspended, third);
        MockCredentialStore.SetupReveal("credential-1", TotpTestData.Secret);
        MockCredentialStore.SetupReveal("credential-3", TotpTestData.Secret);
        SetupUpdate(first);
        SetupUpdate(third);
        SetupSaveChanges();
        SetupFailureRecorded(InteractiveSecondFactorErrors.InvalidCode);

        var result = await CompleteAsync("not a code", CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.InvalidCode, result.Error);
        Assert.Equal(1, first.FailureCount);
        Assert.Equal(100, suspended.FailureCount);
        Assert.Equal(5, third.FailureCount);
    }

    [Fact]
    public async Task CompleteAsync_CodeOfTheSecondAuthenticator_SpendsThatOneAlone()
    {
        byte[] otherSecret = [.. TotpTestData.Secret.Reverse()];
        var first = TotpTestData.CreateCredential("credential-1");
        var second = TotpTestData.CreateCredential("credential-2");
        SetupCredentials(first, second);
        MockCredentialStore.SetupReveal("credential-1", TotpTestData.Secret);
        MockCredentialStore.SetupReveal("credential-2", otherSecret);
        SetupUpdate(second);
        SetupSaveChanges();
        SetupSuccessRecorded();

        var result = await CompleteAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep, otherSecret),
            CancellationToken.None
        );

        Assert.True(result.IsAccepted);
        Assert.Equal(0, first.FailureCount);
        Assert.Equal(TotpTestData.CurrentStep, TotpTestData.ReadLastAcceptedStep(second));
    }

    [Fact]
    public async Task CompleteAsync_AnotherRequestSpentTheCodeFirst_IsRefused()
    {
        // The other request's save wins, so the second read sees the spent step.
        var spentElsewhere = TotpTestData.CreateCredential(
            lastAcceptedStep: TotpTestData.CurrentStep
        );
        var fresh = TotpTestData.CreateCredential();
        var reads = 0;
        SetupEnabled();
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() => [++reads == 1 ? fresh : spentElsewhere]);
        MockCredentialStore.SetupReveal("credential-1", TotpTestData.Secret);
        SetupUpdate(fresh);
        SetupUpdate(spentElsewhere);
        var saves = 0;
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
                ++saves == 1
                    ? ValueTask.FromException(new StoreConcurrencyException())
                    : ValueTask.CompletedTask
            )
            .Verifiable(Times.Exactly(2));
        SetupFailureRecorded(InteractiveSecondFactorErrors.InvalidCode);

        var result = await CompleteAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep),
            CancellationToken.None
        );

        Assert.Equal(InteractiveSecondFactorErrors.InvalidCode, result.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteAsync_EachSaveLosesItsRace_IsUnavailableAndAuditsNothing(bool isRight)
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() => [TotpTestData.CreateCredential()]);
        MockCredentialStore.SetupReveal("credential-1", TotpTestData.Secret);
        MockCredentialStore
            .Setup(x =>
                x.UpdateAsync(
                    It.IsAny<PersistedLocalAccountCredential>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Throws<StoreConcurrencyException>()
            .Verifiable(Times.Exactly(3));
        var code = isRight ? TotpTestData.GetCode(TotpTestData.CurrentStep) : "not a code";

        // The strict recorder refuses every audit record.
        var result = await CompleteAsync(code, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.Unavailable, result.Error);
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(40003, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.IsType<StoreConcurrencyException>(record.Exception);
    }

    [Fact]
    public async Task CompleteAsync_SecretIsMissing_IsUnavailable()
    {
        SetupCredentials(TotpTestData.CreateCredential());
        MockCredentialStore.SetupReveal("credential-1", secret: null);
        SetupFailureRecorded(InteractiveSecondFactorErrors.Unavailable);

        var result = await CompleteAsync("123456", CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.Unavailable, result.Error);
    }

    [Fact]
    public async Task CompleteAsync_KindIsOff_IsUnavailable()
    {
        SetupEnabled(isEnabled: false);

        var result = await CompleteAsync("123456", CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.Unavailable, result.Error);
    }

    [Fact]
    public async Task CompleteAsync_NoAccount_IsUnavailable()
    {
        SetupEnabled();
        SetupAccount(account: null);

        var result = await CompleteAsync("123456", CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.Unavailable, result.Error);
    }

    #endregion
}
