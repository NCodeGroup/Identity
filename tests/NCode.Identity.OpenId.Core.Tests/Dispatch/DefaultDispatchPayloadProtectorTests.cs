// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Moq;
using NCode.Identity.OpenId.Core.Tests.Persistence;
using NCode.Identity.OpenId.Dispatch;
using NCode.Identity.Secrets.Persistence.Protection;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Dispatch;

public class DefaultDispatchPayloadProtectorTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string Secret = "secret-value";

    private Mock<ISecretProtectorProvider> MockProvider { get; }
    private DefaultDispatchPayloadProtector Protector { get; }

    public DefaultDispatchPayloadProtectorTests()
    {
        MockProvider = CreateStrictMock<ISecretProtectorProvider>();
        Protector = new DefaultDispatchPayloadProtector(MockProvider.Object);
    }

    private static JsonElement CreatePayload() =>
        JsonSerializer.SerializeToElement(new { token = Secret });

    private FakeSecretProtector SetupProvider(SecretOwner owner)
    {
        var fake = new FakeSecretProtector(owner);
        MockProvider
            .Setup(x =>
                x.GetProtectorAsync(
                    owner,
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<ISecretProtector>(fake))
            .Verifiable();
        return fake;
    }

    #region ProtectAsync Tests

    [Fact]
    public async Task ProtectAsync_ThenUnprotectAsync_RoundTripsThePayload()
    {
        var jobId = Guid.NewGuid();
        SetupProvider(SecretOwner.ForTenant(TenantId));

        var protectedPayload = await Protector.ProtectAsync(
            TenantId,
            jobId,
            CreatePayload(),
            CancellationToken.None
        );
        var result = await Protector.UnprotectAsync(
            TenantId,
            jobId,
            protectedPayload,
            CancellationToken.None
        );

        Assert.DoesNotContain(Secret, protectedPayload);
        Assert.Equal(Secret, result.GetProperty("token").GetString());
    }

    [Fact]
    public async Task ProtectAsync_ForThePlatform_UsesThePlatformOwner()
    {
        SetupProvider(SecretOwner.Platform);

        var result = await Protector.ProtectAsync(
            null,
            Guid.NewGuid(),
            CreatePayload(),
            CancellationToken.None
        );

        Assert.StartsWith("fake.", result);
        MockProvider.Verify();
    }

    [Fact]
    public async Task ProtectAsync_Always_UsesTheDispatchJobPayloadPurpose()
    {
        var jobId = Guid.NewGuid();
        var fake = SetupProvider(SecretOwner.ForTenant(TenantId));

        var result = await Protector.ProtectAsync(
            TenantId,
            jobId,
            CreatePayload(),
            CancellationToken.None
        );

        Assert.Equal(SecretProtectionContext.ForDispatchJobPayload(jobId), fake.Contexts[result]);
        Assert.Equal(SecretProtectionPurposes.DispatchJobPayload, fake.Contexts[result].Purpose);
    }

    #endregion

    #region UnprotectAsync Tests

    [Fact]
    public async Task UnprotectAsync_ForAnotherJobId_Throws()
    {
        SetupProvider(SecretOwner.ForTenant(TenantId));
        var protectedPayload = await Protector.ProtectAsync(
            TenantId,
            Guid.NewGuid(),
            CreatePayload(),
            CancellationToken.None
        );

        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await Protector.UnprotectAsync(
                TenantId,
                Guid.NewGuid(),
                protectedPayload,
                CancellationToken.None
            )
        );
    }

    #endregion
}
