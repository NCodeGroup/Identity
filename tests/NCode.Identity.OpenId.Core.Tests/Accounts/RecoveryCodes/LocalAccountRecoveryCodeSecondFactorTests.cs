// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.OpenId.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.RecoveryCodes;

public sealed class LocalAccountRecoveryCodeSecondFactorTests : BaseSignedInAccountTests
{
    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();

    private Mock<IMailSender> MockMailSender { get; }
    private Mock<IMailTransport> MockMailTransport { get; }
    private Mock<IUiLocaleCatalog> MockLocaleCatalog { get; }
    private FakeLogger<LocalAccountRecoveryCodeSecondFactor> Logger { get; } = new();
    private LocalAccountRecoveryCodeSecondFactor Factor { get; }

    public LocalAccountRecoveryCodeSecondFactorTests()
    {
        MockMailSender = CreateStrictMock<IMailSender>();
        MockMailTransport = CreateStrictMock<IMailTransport>();
        MockLocaleCatalog = CreateStrictMock<IUiLocaleCatalog>();

        // A test that mails replaces this default.
        MockMailTransport
            .SetupGet(x => x.IsConfigured)
            .Returns(false)
            .Verifiable(Times.Between(0, int.MaxValue, Moq.Range.Inclusive));
        Factor = new LocalAccountRecoveryCodeSecondFactor(
            MockStoreManagerFactory.Object,
            AccountFinder,
            TotpTestData.CreateSerializer(),
            MockAuditEventRecorder.Object,
            new LocalAccountSecondFactorNotifier(
                MockMailSender.Object,
                MockMailTransport.Object,
                MockLocaleCatalog.Object,
                new FakeTimeProvider(TotpTestData.Now),
                new FakeLogger<LocalAccountSecondFactorNotifier>()
            ),
            new FakeTimeProvider(TotpTestData.Now),
            Logger
        );
    }

    private static PersistedLocalAccountCredential CreateSet(
        string[] codes,
        int failureCount = 0
    ) =>
        new()
        {
            TenantId = TenantId,
            LocalAccountId = LocalAccountId,
            CredentialId = "credential-1",
            Kind = "recovery_code",
            Name = "Recovery codes",
            CreatedWhen = TotpTestData.Now.AddDays(-1),
            FailureCount = failureCount,
            Data = TotpTestData
                .CreateSerializer()
                .Serialize(
                    new RecoveryCodeData([.. codes.Select(HashOf)]),
                    RecoveryCodeJsonContext.Default.Options
                ),
            ConcurrencyToken = "token-1",
        };

    private static string HashOf(string code)
    {
        Span<char> normalized = stackalloc char[RecoveryCodeSets.CodeLength];
        return RecoveryCodeSets.TryNormalize(code, normalized)
            ? RecoveryCodeSets.Hash(normalized)
            : RecoveryCodeSets.Hash(
                code.PadRight(RecoveryCodeSets.CodeLength).AsSpan(0, RecoveryCodeSets.CodeLength)
            );
    }

    private static string[] GenerateCodes()
    {
        var hashes = new string[RecoveryCodeSets.CodeCount];
        using var issued = RecoveryCodeSets.Generate(hashes);
        return issued.Reveal().ToString().Split('\n');
    }

    private static int CountHashes(PersistedLocalAccountCredential set) =>
        TotpTestData
            .CreateSerializer()
            .Deserialize<RecoveryCodeData>(set.Data, RecoveryCodeJsonContext.Default.Options)
            .Hashes.Count;

    private void SetupSet(PersistedLocalAccountCredential set, bool isChanged = true)
    {
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.RecoveryCodesEnabled))
            .Returns(true)
            .Verifiable();
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() => [set]);
        MockCredentialStore
            .Setup(x => x.UpdateAsync(set, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(isChanged ? Times.AtLeastOnce() : Times.Never());
        if (isChanged)
            SetupSaveChanges();
    }

    private void SetupFailureRecorded() =>
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorFailedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    "recovery_code",
                    InteractiveSecondFactorErrors.InvalidCode,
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
                    "recovery_code"
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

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
            "recovery_code",
            response,
            cancellationToken
        );
    }

    [Fact]
    public void Properties_Always_DescribeTheKind()
    {
        Assert.Equal("recovery_code", Factor.Kind);
        Assert.Equal(4, Factor.Order);
        Assert.False(Factor.RequiresScript);
        Assert.False(Factor.IsStandalone);
        Assert.True(Factor.RaisesAuthenticationContext);
        Assert.Equal(["otp", "mfa"], Factor.AuthenticationMethods);
        Assert.Equal("RecoveryCodeOption", Factor.GetDisplayName(Locale));
    }

    [Fact]
    public async Task CompleteAsync_CodeOfTheSet_AcceptsAndSpendsIt()
    {
        var codes = GenerateCodes();
        var set = CreateSet(codes, failureCount: 3);
        SetupSet(set);
        SetupSuccessRecorded();

        var result = await CompleteAsync(codes[2], CancellationToken.None);

        Assert.True(result.IsAccepted);
        Assert.Equal(["otp", "mfa"], result.AuthenticationMethods);
        Assert.Equal(RecoveryCodeSets.CodeCount - 1, CountHashes(set));
        Assert.Equal(TotpTestData.Now, set.LastUsedWhen);
        Assert.Equal(0, set.FailureCount);
    }

    [Fact]
    public async Task CompleteAsync_SetWithAnUnknownMember_KeepsIt()
    {
        var codes = GenerateCodes();
        var set = CreateSet(codes);
        var stored = JsonNode.Parse(set.Data.GetRawText())!.AsObject();
        stored["$payload"]!.AsObject()["future_member"] = 1;
        set.Data = JsonSerializer.Deserialize<JsonElement>(stored.ToJsonString());
        SetupSet(set);
        SetupSuccessRecorded();

        var result = await CompleteAsync(codes[2], CancellationToken.None);

        Assert.True(result.IsAccepted);
        var rewritten = JsonNode.Parse(set.Data.GetRawText())!.AsObject();
        Assert.Equal(1, (int)rewritten["$payload"]!["future_member"]!);
    }

    [Fact]
    public async Task CompleteAsync_CodeOfTheSet_MailsTheAccount()
    {
        var codes = GenerateCodes();
        SetupSet(CreateSet(codes));
        SetupSuccessRecorded();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(true).Verifiable();
        SetupBranding("Acme");
        MockLocaleCatalog
            .Setup(x => x.Select(MockSettings.Object, It.IsAny<IEnumerable<string>>()))
            .Returns(Locale)
            .Verifiable();
        var expected = new LocalAccountNoticeMail(
            Email,
            "Acme",
            "RecoveryCodeUsedMailSubject",
            $"RecoveryCodeUsedMailBodyFormat {RecoveryCodeSets.CodeCount - 1}"
        );
        MockMailSender
            .Setup(x => x.SendAsync(expected, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await CompleteAsync(codes[0], CancellationToken.None);

        Assert.True(result.IsAccepted);
    }

    [Fact]
    public async Task CompleteAsync_SameCodeTwice_RefusesTheSecond()
    {
        var codes = GenerateCodes();
        var set = CreateSet(codes);
        SetupSet(set);
        SetupSuccessRecorded();
        SetupFailureRecorded();

        var first = await CompleteAsync(codes[0], CancellationToken.None);
        var second = await CompleteAsync(codes[0], CancellationToken.None);

        Assert.True(first.IsAccepted);
        Assert.Equal(InteractiveSecondFactorErrors.InvalidCode, second.Error);
        Assert.Equal(RecoveryCodeSets.CodeCount - 1, CountHashes(set));
    }

    [Fact]
    public async Task CompleteAsync_CodeWithSpacesAndLowerCase_Accepts()
    {
        var codes = GenerateCodes();
        var set = CreateSet(codes);
        SetupSet(set);
        SetupSuccessRecorded();

        var typed = codes[1].Replace('-', ' ').ToLowerInvariant();

        var result = await CompleteAsync(typed, CancellationToken.None);

        Assert.True(result.IsAccepted);
        Assert.Equal(RecoveryCodeSets.CodeCount - 1, CountHashes(set));
    }

    [Fact]
    public async Task CompleteAsync_WrongCode_CountsAFailure()
    {
        var set = CreateSet(GenerateCodes(), failureCount: 4);
        SetupSet(set);
        SetupFailureRecorded();

        var result = await CompleteAsync("not a code", CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.InvalidCode, result.Error);
        Assert.Equal(5, set.FailureCount);
        Assert.Equal(RecoveryCodeSets.CodeCount, CountHashes(set));
        Assert.Null(set.LastUsedWhen);
    }

    [Fact]
    public async Task GetStateAsync_EmptySet_HoldsNone()
    {
        var set = CreateSet([]);
        SetupSet(set, isChanged: false);

        var state = await Factor.GetStateAsync(
            MockContext.Object,
            Connection,
            Principal,
            CancellationToken.None
        );

        Assert.Same(InteractiveSecondFactorState.None, state);
    }
}
