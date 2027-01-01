// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.Passwords;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Jose.Json;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class InteractiveSecondFactorVerifierTests : IDisposable
{
    private const string SubjectId = "subject-1";
    private const string AttemptKey = "second-factor:subject-1";

    private static ClaimsPrincipal Principal { get; } = new();

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<OpenIdContext> MockContext { get; }
    private Mock<IPasswordAttemptLimiter> MockLimiter { get; }
    private Mock<IPostCommitSecurityEffects> MockEffects { get; }
    private ResolvedConnection Connection { get; }

    public InteractiveSecondFactorVerifierTests()
    {
        MockContext = MockRepository.Create<OpenIdContext>();
        MockLimiter = MockRepository.Create<IPasswordAttemptLimiter>();
        MockEffects = MockRepository.Create<IPostCommitSecurityEffects>();
        Connection = new ResolvedConnection
        {
            Connection = new PersistedConnection
            {
                TenantId = "tenant-1",
                ConnectionId = "connection-1",
                Name = "local",
                Strategy = ConnectionStrategyNames.Local,
                DisplayName = "Local",
                IsSystem = false,
                IsEnabled = true,
                Options = JsonElements.EmptyObject,
                Settings = new PersistedConnectionSettings
                {
                    TenantId = "tenant-1",
                    ConnectionId = "connection-1",
                    Value = JsonElements.EmptyObject,
                },
            },
            Strategy = MockRepository.Create<IConnectionStrategy>().Object,
            Settings = MockRepository.Create<IReadOnlySettingCollection>().Object,
        };
    }

    public void Dispose() => MockRepository.Verify();

    private InteractiveSecondFactorVerifier CreateVerifier(
        params Mock<IInteractiveSecondFactor>[] factors
    ) =>
        new(
            new DefaultInteractiveSecondFactorCatalog(factors.Select(factor => factor.Object)),
            MockLimiter.Object,
            MockEffects.Object
        );

    private Mock<IInteractiveSecondFactor> CreateFactor(
        string kind,
        bool isStandalone,
        bool raisesContext
    )
    {
        var mockFactor = MockRepository.Create<IInteractiveSecondFactor>();
        mockFactor.SetupGet(x => x.Kind).Returns(kind).Verifiable();
        mockFactor.SetupGet(x => x.Order).Returns(1).Verifiable();
        mockFactor.SetupGet(x => x.IsStandalone).Returns(isStandalone).Verifiable();
        mockFactor
            .SetupGet(x => x.RaisesAuthenticationContext)
            .Returns(raisesContext)
            .Verifiable(Times.AtMost(2));
        return mockFactor;
    }

    // A factor that the verifier judges without reading the catalog.
    private Mock<IInteractiveSecondFactor> CreateJudgedFactor(bool raisesContext)
    {
        var mockFactor = MockRepository.Create<IInteractiveSecondFactor>();
        mockFactor.SetupGet(x => x.RaisesAuthenticationContext).Returns(raisesContext).Verifiable();
        return mockFactor;
    }

    private void SetupState(
        Mock<IInteractiveSecondFactor> mockFactor,
        bool holdsCredential,
        bool canComplete
    ) =>
        mockFactor
            .Setup(x =>
                x.GetStateAsync(
                    MockContext.Object,
                    Connection,
                    Principal,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(InteractiveSecondFactorState.Create(holdsCredential, canComplete))
            .Verifiable(Times.Once());

    private void SetupComplete(
        Mock<IInteractiveSecondFactor> mockFactor,
        InteractiveSecondFactorCompleteResult result
    ) =>
        mockFactor
            .Setup(x =>
                x.CompleteAsync(
                    MockContext.Object,
                    Connection,
                    Principal,
                    "flow-1",
                    It.Is<Secret<char>>(secret => SecretArguments.Reveals(secret, "123456")),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();

    private void SetupLimit(bool isReached) =>
        MockLimiter
            .Setup(x =>
                x.IsLimitReachedAsync(
                    MockContext.Object,
                    Connection,
                    AttemptKey,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(isReached)
            .Verifiable();

    private void SetupCount() =>
        MockLimiter
            .Setup(x =>
                x.RecordFailureAsync(
                    MockContext.Object,
                    Connection,
                    AttemptKey,
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private async ValueTask<InteractiveSecondFactorCompleteResult> CompleteAsync(
        Mock<IInteractiveSecondFactor> mockFactor,
        CancellationToken cancellationToken
    )
    {
        using var response = Secret.Create("123456".AsSpan());
        var verifier = new InteractiveSecondFactorVerifier(
            MockRepository.Create<IInteractiveSecondFactorCatalog>().Object,
            MockLimiter.Object,
            MockEffects.Object
        );
        return await verifier.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            SubjectId,
            mockFactor.Object,
            "flow-1",
            response,
            cancellationToken
        );
    }

    #region GetHeldAsync Tests

    [Fact]
    public async Task GetHeldAsync_NoAuthenticator_ReadsTheStandaloneKindsAlone()
    {
        var standalone = CreateFactor("totp", isStandalone: true, raisesContext: true);
        var standIn = CreateFactor("recovery_code", isStandalone: false, raisesContext: true);
        SetupState(standalone, holdsCredential: false, canComplete: false);

        var held = await CreateVerifier(standalone, standIn)
            .GetHeldAsync(MockContext.Object, Connection, Principal, CancellationToken.None);

        Assert.False(held.HoldsAuthenticator);
        Assert.Empty(held.Completable);
    }

    [Fact]
    public async Task GetHeldAsync_Authenticator_ListsEachRaisingKindThatCanComplete()
    {
        var suspended = CreateFactor("a", isStandalone: true, raisesContext: true);
        var totp = CreateFactor("b", isStandalone: true, raisesContext: true);
        var standIn = CreateFactor("c", isStandalone: false, raisesContext: true);
        var mailed = CreateFactor("d", isStandalone: false, raisesContext: false);
        SetupState(suspended, holdsCredential: true, canComplete: false);
        SetupState(totp, holdsCredential: true, canComplete: true);
        SetupState(standIn, holdsCredential: true, canComplete: true);

        var held = await CreateVerifier(suspended, totp, standIn, mailed)
            .GetHeldAsync(MockContext.Object, Connection, Principal, CancellationToken.None);

        Assert.True(held.HoldsAuthenticator);
        Assert.Equal([totp.Object, standIn.Object], held.Completable);
    }

    #endregion

    #region CompleteAsync Tests

    [Fact]
    public async Task CompleteAsync_RaisingKindAccepted_CountsTheAttemptAndClearsTheCount()
    {
        var factor = CreateJudgedFactor(raisesContext: true);
        SetupLimit(isReached: false);
        SetupCount();
        var accepted = InteractiveSecondFactorCompleteResult.Accepted(["otp", "mfa"]);
        SetupComplete(factor, accepted);
        var mockTenant = MockRepository.Create<OpenIdTenant>();
        mockTenant.SetupGet(x => x.TenantId).Returns("tenant-1").Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        MockEffects
            .Setup(x => x.ResetPasswordAttemptsAsync("tenant-1", "connection-1", AttemptKey))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await CompleteAsync(factor, CancellationToken.None);

        Assert.Same(accepted, result);
    }

    [Fact]
    public async Task CompleteAsync_RaisingKindRefused_KeepsTheCount()
    {
        var factor = CreateJudgedFactor(raisesContext: true);
        SetupLimit(isReached: false);
        SetupCount();
        SetupComplete(factor, InteractiveSecondFactorCompleteResult.Refused("invalid_code"));

        var result = await CompleteAsync(factor, CancellationToken.None);

        Assert.Equal("invalid_code", result.Error);
    }

    [Fact]
    public async Task CompleteAsync_LimitReached_JudgesNothing()
    {
        var factor = CreateJudgedFactor(raisesContext: true);
        SetupLimit(isReached: true);

        var result = await CompleteAsync(factor, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.TooManyAttempts, result.Error);
    }

    [Fact]
    public async Task CompleteAsync_MailedKind_CountsNothing()
    {
        var factor = CreateJudgedFactor(raisesContext: false);
        SetupComplete(factor, InteractiveSecondFactorCompleteResult.Accepted(["otp", "mfa"]));

        var result = await CompleteAsync(factor, CancellationToken.None);

        Assert.True(result.IsAccepted);
    }

    [Fact]
    public async Task CompleteAsync_RaisingKind_CountsTheAttemptBeforeJudging()
    {
        var order = new List<string>();
        var factor = CreateJudgedFactor(raisesContext: true);
        SetupLimit(isReached: false);
        MockLimiter
            .Setup(x =>
                x.RecordFailureAsync(
                    MockContext.Object,
                    Connection,
                    AttemptKey,
                    CancellationToken.None
                )
            )
            .Callback(() => order.Add("counted"))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        factor
            .Setup(x =>
                x.CompleteAsync(
                    MockContext.Object,
                    Connection,
                    Principal,
                    "flow-1",
                    It.Is<Secret<char>>(secret => SecretArguments.Reveals(secret, "123456")),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(() => order.Add("judged"))
            .ReturnsAsync(InteractiveSecondFactorCompleteResult.Refused("invalid_code"))
            .Verifiable();

        await CompleteAsync(factor, CancellationToken.None);

        Assert.Equal(["counted", "judged"], order);
    }

    #endregion
}
