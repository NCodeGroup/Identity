// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Authentication.Enrollments;
using NCode.Identity.OpenId.Accounts.Authentication.Passkeys;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.WebAuthn;
using NCode.Identity.WebAuthn.TestSupport;
using NCode.Jose;
using NCode.Secrets;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Passkeys;

public sealed class LocalAccountPasskeySecondFactorTests : BaseSignedInAccountTests
{
    private const string FlowId = "flow-1";
    private const string CredentialId = "credential-1";
    private const string Issuer = "https://op.example/acme";
    private const string Origin = "https://op.example";

    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();
    private static PendingEnrollmentOwner Owner { get; } =
        new("passkey.assertion", LocalAccountId, PrincipalId);

    private static byte[] Challenge { get; } = [.. Enumerable.Range(1, 32).Select(x => (byte)x)];

    private Mock<IPendingEnrollments> MockPendingEnrollments { get; }
    private IWebAuthnCeremonies Ceremonies { get; }
    private WebAuthnTestAuthenticator Authenticator { get; } = new();
    private FakeLogger<LocalAccountPasskeySecondFactor> Logger { get; } = new();
    private LocalAccountPasskeySecondFactor Factor { get; }

    public LocalAccountPasskeySecondFactorTests()
    {
        MockPendingEnrollments = CreateStrictMock<IPendingEnrollments>();
        Ceremonies = new ServiceCollection()
            .AddSecretsLibrary()
            .AddJoseLibrary()
            .AddWebAuthnLibrary()
            .ServiceCollection.BuildServiceProvider()
            .GetRequiredService<IWebAuthnCeremonies>();
        Factor = new LocalAccountPasskeySecondFactor(
            MockStoreManagerFactory.Object,
            AccountFinder,
            MockPendingEnrollments.Object,
            Ceremonies,
            TotpTestData.CreateSerializer(),
            MockAuditEventRecorder.Object,
            new FakeTimeProvider(TotpTestData.Now),
            Logger
        );
        Authenticator.UserHandle = PasskeyRelyingParties.CreateUserId(
            TenantId,
            LocalAccountStoreSetup.ConnectionId,
            LocalAccountId
        );
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        Authenticator.Dispose();
    }

    private void SetupEnabled() =>
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.PasskeyEnabled))
            .Returns(true)
            .Verifiable();

    private void SetupIssuer(string issuer = Issuer)
    {
        SetupBranding("Acme");
        MockTenant.SetupGet(x => x.Issuer).Returns(issuer).Verifiable();
    }

    private void SetupReveal(byte[] challenge) =>
        MockPendingEnrollments
            .Setup(x =>
                x.TryRevealAsync(
                    MockContext.Object,
                    Owner,
                    FlowId,
                    It.IsAny<IBufferWriter<byte>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    OpenIdContext _,
                    PendingEnrollmentOwner _,
                    string _,
                    IBufferWriter<byte> destination,
                    CancellationToken _
                ) =>
                {
                    destination.Write(challenge);
                    return true;
                }
            )
            .Verifiable();

    private void SetupTake(params bool[] results)
    {
        var next = 0;
        MockPendingEnrollments
            .Setup(x =>
                x.TakeAsync(MockContext.Object, Owner, FlowId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(() => results[next++])
            .Verifiable(Times.Exactly(results.Length));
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
                    SecondFactorKinds.Passkey,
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
                    SecondFactorKinds.Passkey
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private static WebAuthnRelyingParty CreateRelyingParty() =>
        new()
        {
            Id = "op.example",
            Name = "Acme",
            Origin = Origin,
        };

    // Stores the passkey a registration of the authenticator creates, as the enroller does.
    private PersistedLocalAccountCredential CreateStoredPasskey(
        WebAuthnTestAuthenticator authenticator,
        string credentialId = CredentialId,
        string relyingPartyId = "op.example",
        uint signCount = 0
    )
    {
        var options = Ceremonies.CreateRegistrationOptions(
            new WebAuthnRegistrationOptionsRequest
            {
                RelyingParty = CreateRelyingParty(),
                User = new WebAuthnUser
                {
                    Id = "user-handle"u8.ToArray(),
                    Name = UserName,
                    DisplayName = UserName,
                },
                Challenge = Challenge,
            }
        );
        var registration = Ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = Challenge,
                Response = authenticator.CreateRegistrationResponse(options, Origin),
            }
        );
        Assert.True(registration.IsVerified);
        var registered = registration.Credential;

        var data = new PasskeyCredentialData
        {
            CredentialId = BinaryTextEncoding.EncodeToString(
                registered.Id.Span,
                BinaryTextFormat.Base64UrlStrict
            ),
            PublicKey = BinaryTextEncoding.EncodeToString(
                registered.PublicKey.Span,
                BinaryTextFormat.Base64UrlStrict
            ),
            RelyingPartyId = relyingPartyId,
            SignCount = signCount,
            Transports = registered.Transports,
            IsUserVerified = false,
            IsBackupEligible = registered.IsBackupEligible,
            IsBackedUp = registered.IsBackedUp,
            Aaguid = registered.Aaguid,
        };
        var credential = TotpTestData.CreateCredential(credentialId, kind: "passkey");
        credential.Data = TotpTestData
            .CreateSerializer()
            .Serialize(data, PasskeyJsonContext.Default.Options);
        return credential;
    }

    private static PasskeyCredentialData ReadData(PersistedLocalAccountCredential credential) =>
        TotpTestData
            .CreateSerializer()
            .Deserialize<PasskeyCredentialData>(
                credential.Data,
                PasskeyJsonContext.Default.Options
            );

    // The response the authenticator gives to the options of an assertion that carry the challenge.
    private string CreateResponse(WebAuthnTestAuthenticator authenticator, byte[] challenge)
    {
        var options = Ceremonies.CreateAuthenticationOptions(
            new WebAuthnAuthenticationOptionsRequest
            {
                RelyingPartyId = "op.example",
                Challenge = challenge,
            }
        );
        return authenticator.CreateAuthenticationResponse(options, Origin);
    }

    private void SetupStored(params PersistedLocalAccountCredential[] credentials)
    {
        SetupIssuer();
        SetupEnabled();
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() => credentials);
    }

    private async ValueTask<InteractiveSecondFactorCompleteResult> CompleteAsync(
        string response,
        CancellationToken cancellationToken
    )
    {
        using var secret = Secret.Create(response.AsSpan());
        return await Factor.CompleteAsync(
            MockContext.Object,
            Connection,
            Principal,
            FlowId,
            secret,
            cancellationToken
        );
    }

    #region Properties Tests

    [Fact]
    public void Properties_Always_DescribeThePasskey()
    {
        Assert.Equal(SecondFactorKinds.Passkey, Factor.Kind);
        Assert.Equal(1, Factor.Order);
        Assert.True(Factor.RequiresScript);
        Assert.True(Factor.IsStandalone);
        Assert.True(Factor.RaisesAuthenticationContext);
        Assert.Equal(["pop", "user", "mfa"], Factor.AuthenticationMethods);
        Assert.Equal("PasskeyOption", Factor.GetDisplayName(Locale));
    }

    #endregion

    #region GetStateAsync Tests

    [Fact]
    public async Task GetStateAsync_PasskeyOfAnotherHost_HoldsNone()
    {
        var passkey = CreateStoredPasskey(Authenticator, relyingPartyId: "other.example");
        SetupStored(passkey);

        var state = await Factor.GetStateAsync(
            MockContext.Object,
            Connection,
            Principal,
            CancellationToken.None
        );

        Assert.Same(InteractiveSecondFactorState.None, state);
    }

    [Fact]
    public async Task GetStateAsync_PasskeyOfTheTenant_HoldsAndCompletes()
    {
        SetupStored(CreateStoredPasskey(Authenticator));

        var state = await Factor.GetStateAsync(
            MockContext.Object,
            Connection,
            Principal,
            CancellationToken.None
        );

        Assert.True(state.HoldsCredential);
        Assert.True(state.CanComplete);
    }

    #endregion

    #region GetScriptOptionsOrDefaultAsync Tests

    [Fact]
    public async Task GetScriptOptionsOrDefaultAsync_BegunFlow_ListsTheAccountsPasskeys()
    {
        var passkey = CreateStoredPasskey(Authenticator);
        SetupStored(passkey);
        SetupReveal(Challenge);

        var options = await Factor.GetScriptOptionsOrDefaultAsync(
            MockContext.Object,
            Connection,
            Principal,
            FlowId,
            CancellationToken.None
        );

        Assert.NotNull(options);
        var json = System.Text.Json.JsonElement.Parse(options);
        Assert.Equal("op.example", json.GetProperty("rpId").GetString());
        var allowed = json.GetProperty("allowCredentials");
        Assert.Equal(1, allowed.GetArrayLength());
        Assert.Equal(ReadData(passkey).CredentialId, allowed[0].GetProperty("id").GetString());
    }

    #endregion

    #region CompleteAsync Tests

    [Fact]
    public async Task CompleteAsync_ResponseOfTheAuthenticator_AcceptsWithPopUserMfa()
    {
        var passkey = CreateStoredPasskey(Authenticator);
        passkey.FailureCount = 3;
        SetupStored(passkey);
        SetupReveal(Challenge);
        SetupTake(true);
        SetupUpdate(passkey);
        SetupSaveChanges();
        SetupSuccessRecorded();
        Authenticator.SignCount = 7;

        var result = await CompleteAsync(
            CreateResponse(Authenticator, Challenge),
            CancellationToken.None
        );

        Assert.True(result.IsAccepted);
        Assert.Equal(["pop", "user", "mfa"], result.AuthenticationMethods);
        var data = ReadData(passkey);
        Assert.Equal(Authenticator.SignCount, data.SignCount);
        Assert.True(data.SignCount > 0);
        Assert.True(data.IsUserVerified);
        Assert.Equal(TotpTestData.Now, passkey.LastUsedWhen);
        Assert.Equal(0, passkey.FailureCount);
    }

    [Fact]
    public async Task CompleteAsync_PasskeyDataWithAnUnknownMember_KeepsIt()
    {
        var passkey = CreateStoredPasskey(Authenticator);
        var stored = JsonNode.Parse(passkey.Data.GetRawText())!.AsObject();
        stored["$payload"]!.AsObject()["future_member"] = 1;
        passkey.Data = JsonSerializer.Deserialize<JsonElement>(stored.ToJsonString());
        SetupStored(passkey);
        SetupReveal(Challenge);
        SetupTake(true);
        SetupUpdate(passkey);
        SetupSaveChanges();
        SetupSuccessRecorded();
        Authenticator.SignCount = 7;

        var result = await CompleteAsync(
            CreateResponse(Authenticator, Challenge),
            CancellationToken.None
        );

        Assert.True(result.IsAccepted);
        var rewritten = JsonNode.Parse(passkey.Data.GetRawText())!.AsObject();
        Assert.Equal(1, (int)rewritten["$payload"]!["future_member"]!);
    }

    [Fact]
    public async Task CompleteAsync_SameFlowTwice_RefusesTheSecond()
    {
        var passkey = CreateStoredPasskey(Authenticator);
        SetupStored(passkey);
        SetupReveal(Challenge);
        SetupTake(true, false);
        SetupUpdate(passkey);
        SetupSaveChanges();
        SetupSuccessRecorded();
        Authenticator.SignCount = 7;
        var response = CreateResponse(Authenticator, Challenge);

        var first = await CompleteAsync(response, CancellationToken.None);
        var second = await CompleteAsync(response, CancellationToken.None);

        Assert.True(first.IsAccepted);
        Assert.Equal(InteractiveSecondFactorErrors.InvalidPasskey, second.Error);
    }

    [Fact]
    public async Task CompleteAsync_CounterNotAdvanced_RefusesAndAudits()
    {
        var passkey = CreateStoredPasskey(Authenticator, signCount: 50);
        SetupStored(passkey);
        SetupReveal(Challenge);
        SetupTake(true);
        SetupUpdate(passkey);
        SetupSaveChanges();
        SetupFailureRecorded(InteractiveSecondFactorErrors.SignatureCounterNotAdvanced);

        var result = await CompleteAsync(
            CreateResponse(Authenticator, Challenge),
            CancellationToken.None
        );

        Assert.Equal(InteractiveSecondFactorErrors.SignatureCounterNotAdvanced, result.Error);
        Assert.Equal(1, passkey.FailureCount);
        Assert.Equal(50u, ReadData(passkey).SignCount);
        Assert.Null(passkey.LastUsedWhen);
    }

    [Fact]
    public async Task CompleteAsync_AnotherCredential_Refuses()
    {
        using var other = new WebAuthnTestAuthenticator();
        other.UserHandle = Authenticator.UserHandle;
        var passkey = CreateStoredPasskey(Authenticator);
        SetupStored(passkey);
        SetupReveal(Challenge);
        SetupTake(true);
        SetupFailureRecorded(InteractiveSecondFactorErrors.InvalidPasskey);

        var result = await CompleteAsync(CreateResponse(other, Challenge), CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.InvalidPasskey, result.Error);
        Assert.Equal(0, passkey.FailureCount);
    }

    #endregion
}
