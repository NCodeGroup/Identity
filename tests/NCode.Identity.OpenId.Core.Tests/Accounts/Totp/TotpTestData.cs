// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.Authentication.Totp;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Totp;

// A stored authenticator, its secret and the codes an authenticator app shows for it.
internal static class TotpTestData
{
    public static DateTimeOffset Now { get; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public static long CurrentStep { get; } = TotpCodes.GetStep(30, Now);

    public static byte[] Secret { get; } =
    [.. Enumerable.Range(1, 20).Select(value => (byte)value)];

    public static IPersistedPayloadSerializer CreateSerializer() =>
        new ServiceCollection()
            .AddPersistedPayloadSerializer()
            .BuildServiceProvider()
            .GetRequiredService<IPersistedPayloadSerializer>();

    public static string GetCode(long step, byte[]? secret = null)
    {
        var code = TotpCodes.Compute(TotpAlgorithms.Sha1, 6, secret ?? Secret, step);
        return code.ToString("D6", CultureInfo.InvariantCulture);
    }

    public static PersistedLocalAccountCredential CreateCredential(
        string credentialId = "credential-1",
        long lastAcceptedStep = 0,
        int failureCount = 0,
        string kind = "totp",
        DateTimeOffset? createdWhen = null
    ) =>
        new()
        {
            TenantId = "tenant-1",
            LocalAccountId = "account-1",
            CredentialId = credentialId,
            Kind = kind,
            Name = "Phone",
            CreatedWhen = createdWhen ?? Now.AddDays(-1),
            FailureCount = failureCount,
            Data = CreateSerializer()
                .Serialize(
                    TotpCredentialData.CreateEnrolled(lastAcceptedStep),
                    TotpJsonContext.Default.Options
                ),
            HasSecret = true,
            ConcurrencyToken = "token-1",
        };

    public static long ReadLastAcceptedStep(PersistedLocalAccountCredential credential) =>
        CreateSerializer()
            .Deserialize<TotpCredentialData>(credential.Data, TotpJsonContext.Default.Options)
            .LastAcceptedStep;

    public static void SetupCredentials(
        this Mock<ILocalAccountCredentialStore> mockStore,
        Func<IReadOnlyList<PersistedLocalAccountCredential>> read
    ) =>
        mockStore
            .Setup(x => x.GetByAccountAsync("account-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(read)
            .Verifiable();

    public static void SetupReveal(
        this Mock<ILocalAccountCredentialStore> mockStore,
        string credentialId,
        byte[]? secret
    ) =>
        mockStore
            .Setup(x =>
                x.RevealSecretAsync(
                    "account-1",
                    credentialId,
                    It.IsAny<IBufferWriter<byte>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (string _, string _, IBufferWriter<byte> destination, CancellationToken _) =>
                {
                    destination.Write(secret);
                    return secret is not null;
                }
            )
            .Verifiable();
}
