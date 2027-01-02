// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication.Enrollments;
using NCode.Identity.OpenId.Accounts.Authentication.Passkeys;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.WebAuthn;
using NCode.Identity.WebAuthn.TestSupport;
using NCode.Jose;
using NCode.Secrets;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Passkeys;

public sealed class LocalAccountPasskeyEnrollerTests : BaseSignedInAccountTests
{
    private const string EnrollmentId = "enrollment-1";
    private const string CredentialId = "credential-new";
    private const string Issuer = "https://op.example/acme";
    private const string Origin = "https://op.example";

    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();
    private static PendingEnrollmentOwner Owner { get; } =
        new("passkey", LocalAccountId, "session-1");

    private static byte[] Challenge { get; } = [.. Enumerable.Range(1, 32).Select(x => (byte)x)];

    private Mock<IPendingEnrollments> MockPendingEnrollments { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IMailTransport> MockMailTransport { get; }
    private IWebAuthnCeremonies Ceremonies { get; }
    private WebAuthnTestAuthenticator Authenticator { get; } = new();
    private LocalAccountPasskeyEnroller Enroller { get; }
    private InteractiveSecondFactorEnrollmentContext Context { get; }

    public LocalAccountPasskeyEnrollerTests()
    {
        MockPendingEnrollments = CreateStrictMock<IPendingEnrollments>();
        MockCryptoService = CreateStrictMock<ICryptoService>();
        MockMailTransport = CreateStrictMock<IMailTransport>();
        Ceremonies = new ServiceCollection()
            .AddSecretsLibrary()
            .AddJoseLibrary()
            .AddWebAuthnLibrary()
            .ServiceCollection.BuildServiceProvider()
            .GetRequiredService<IWebAuthnCeremonies>();
        Enroller = new LocalAccountPasskeyEnroller(
            MockStoreManagerFactory.Object,
            AccountFinder,
            MockPendingEnrollments.Object,
            Ceremonies,
            MockCryptoService.Object,
            TotpTestData.CreateSerializer(),
            new LocalAccountSecondFactorNotifier(
                CreateStrictMock<IMailSender>().Object,
                MockMailTransport.Object,
                CreateStrictMock<IUiLocaleCatalog>().Object,
                new FakeTimeProvider(TotpTestData.Now),
                new FakeLogger<LocalAccountSecondFactorNotifier>()
            ),
            MockAuditEventRecorder.Object,
            new FakeTimeProvider(TotpTestData.Now)
        );
        Context = new InteractiveSecondFactorEnrollmentContext
        {
            OpenIdContext = MockContext.Object,
            Connection = Connection,
            Principal = Principal,
            BindingId = "session-1",
            Locale = Locale,
        };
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
                    EnrollmentId,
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

    private void SetupTake() =>
        MockPendingEnrollments
            .Setup(x =>
                x.TakeAsync(MockContext.Object, Owner, EnrollmentId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true)
            .Verifiable();

    private static WebAuthnRelyingParty CreateRelyingParty() =>
        new()
        {
            Id = "op.example",
            Name = "Acme",
            Origin = Origin,
        };

    // The response the authenticator gives to the options of a registration that carry the challenge.
    private string CreateResponse(byte[] challenge)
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
                Challenge = challenge,
            }
        );
        return Authenticator.CreateRegistrationResponse(options, Origin);
    }

    private static PersistedLocalAccountCredential CreatePasskey(string credentialId, byte[] id)
    {
        var data = new PasskeyCredentialData
        {
            CredentialId = BinaryTextEncoding.EncodeToString(id, BinaryTextFormat.Base64UrlStrict),
            PublicKey = "AQID",
            RelyingPartyId = "op.example",
            SignCount = 0,
            Transports = ["internal"],
            IsUserVerified = true,
            IsBackupEligible = false,
            IsBackedUp = false,
            Aaguid = Guid.Empty,
        };
        var credential = TotpTestData.CreateCredential(credentialId, kind: "passkey");
        credential.Data = TotpTestData
            .CreateSerializer()
            .Serialize(data, PasskeyJsonContext.Default.Options);
        return credential;
    }

    private async ValueTask<InteractiveSecondFactorEnrollmentResult> ConfirmAsync(
        string response,
        CancellationToken cancellationToken
    )
    {
        using var secret = Secret.Create(response.AsSpan());
        return await Enroller.ConfirmAsync(
            Context,
            EnrollmentId,
            secret,
            "  My key ",
            cancellationToken
        );
    }

    #region CanEnrollAsync Tests

    [Fact]
    public async Task CanEnrollAsync_IssuerOnAnIpAddress_ReturnsFalse()
    {
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockTenant.SetupGet(x => x.Issuer).Returns("https://127.0.0.1").Verifiable();

        Assert.False(await Enroller.CanEnrollAsync(Context, CancellationToken.None));
    }

    #endregion

    #region GetSetupOrDefaultAsync Tests

    [Fact]
    public async Task GetSetupOrDefaultAsync_HeldPasskey_IsExcluded()
    {
        byte[] heldId = [9, 8, 7, 6];
        SetupIssuer();
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupReveal(Challenge);
        var held = CreatePasskey("credential-0", heldId);
        MockCredentialStore.SetupCredentials(() => [held]);

        using var setup = await Enroller.GetSetupOrDefaultAsync(
            Context,
            EnrollmentId,
            CancellationToken.None
        );

        Assert.NotNull(setup);
        Assert.NotNull(setup.ScriptOptions);
        var options = System.Text.Json.JsonElement.Parse(setup.ScriptOptions);
        var excluded = options.GetProperty("excludeCredentials");
        var expected = BinaryTextEncoding.EncodeToString(heldId, BinaryTextFormat.Base64UrlStrict);
        Assert.Equal(1, excluded.GetArrayLength());
        Assert.Equal(expected, excluded[0].GetProperty("id").GetString());
    }

    #endregion

    #region ConfirmAsync Tests

    [Fact]
    public async Task ConfirmAsync_ResponseOfTheAuthenticator_StoresThePasskey()
    {
        SetupIssuer();
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupReveal(Challenge);
        SetupTake();
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns(CredentialId)
            .Verifiable();
        MockCredentialStore.SetupCredentials(() => []);
        var externalId = PasskeyRelyingParties.CreateExternalId(Authenticator.CredentialId.Span);
        MockCredentialStore
            .Setup(x =>
                x.GetByExternalIdOrDefaultAsync(
                    "passkey",
                    externalId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((PersistedLocalAccountCredential?)null)
            .Verifiable();
        PersistedLocalAccountCredential? stored = null;
        MockCredentialStore
            .Setup(x =>
                x.AddAsync(
                    It.IsAny<PersistedLocalAccountCredential>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    PersistedLocalAccountCredential credential,
                    ReadOnlyMemory<byte> _,
                    CancellationToken _
                ) => stored = credential
            )
            .ReturnsAsync(true)
            .Verifiable();
        SetupSaveChanges();
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorEnrolledAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    SecondFactorKinds.Passkey,
                    CredentialId
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(false).Verifiable();
        var response = CreateResponse(Challenge);

        var result = await ConfirmAsync(response, CancellationToken.None);

        Assert.True(result.IsAccepted);
        Assert.Equal(CredentialId, result.CredentialId);
        Assert.NotNull(stored);
        Assert.Equal(SecondFactorKinds.Passkey, stored.Kind);
        Assert.Equal("My key", stored.Name);
        Assert.Equal(externalId, stored.ExternalId);
        Assert.False(stored.HasSecret);
        var data = TotpTestData
            .CreateSerializer()
            .Deserialize<PasskeyCredentialData>(stored.Data, PasskeyJsonContext.Default.Options);
        var expectedId = BinaryTextEncoding.EncodeToString(
            Authenticator.CredentialId.Span,
            BinaryTextFormat.Base64UrlStrict
        );
        Assert.Equal(expectedId, data.CredentialId);
        Assert.Equal("op.example", data.RelyingPartyId);
    }

    [Fact]
    public async Task ConfirmAsync_WrongChallenge_RefusesAndSpendsTheChallenge()
    {
        SetupIssuer();
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupReveal(Challenge);
        SetupTake();
        var otherChallenge = Challenge.Reverse().ToArray();
        var response = CreateResponse(otherChallenge);

        var result = await ConfirmAsync(response, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.InvalidPasskey, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_TenthPasskeyHeld_RefusesTooManyCredentials()
    {
        SetupIssuer();
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupReveal(Challenge);
        SetupTake();
        var held = Enumerable
            .Range(0, LocalAccountPasskeyEnroller.MaxPasskeys)
            .Select(index => CreatePasskey($"credential-{index}", [(byte)index]))
            .ToList();
        MockCredentialStore.SetupCredentials(() => held);
        var response = CreateResponse(Challenge);

        var result = await ConfirmAsync(response, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.TooManyCredentials, result.Error);
    }

    #endregion
}
