// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Text.Json;
using NCode.Buffers;
using NCode.Identity.Dispatch;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Dispatch;

/// <summary>
/// Provides the default implementation of <see cref="IDispatchPayloadProtector"/> that protects the payload of a stored
/// job under the master key of its owner, the job's tenant or the platform.
/// </summary>
/// <remarks>
/// The plaintext is written to and read from sensitive buffers and never becomes a string.
/// </remarks>
/// <param name="secretProtectorProvider">The provider of the protector of an owner.</param>
// See ADR-1235 and ADR-1558.
internal sealed class DefaultDispatchPayloadProtector(
    ISecretProtectorProvider secretProtectorProvider
) : IDispatchPayloadProtector
{
    /// <summary>
    /// Gets the owner whose master key protects a job's payload: the job's tenant, or the platform for a platform job.
    /// </summary>
    /// <param name="tenantId">The identifier of the job's tenant, or <see langword="null"/> for a platform job.</param>
    /// <returns>The owner of the job's payload.</returns>
    private static SecretOwner GetOwner(string? tenantId) =>
        tenantId is null ? SecretOwner.Platform : SecretOwner.ForTenant(tenantId);

    /// <summary>
    /// Gets the provider of the protector of an owner.
    /// </summary>
    private ISecretProtectorProvider SecretProtectorProvider { get; } = secretProtectorProvider;

    /// <inheritdoc />
    public async ValueTask<string> ProtectAsync(
        string? tenantId,
        Guid jobId,
        JsonElement payload,
        CancellationToken cancellationToken
    )
    {
        using var buffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            payload.WriteTo(writer);
        }

        var owner = GetOwner(tenantId);
        var protector = await SecretProtectorProvider.GetProtectorAsync(
            owner,
            [],
            cancellationToken
        );

        var protectionContext = SecretProtectionContext.ForDispatchJobPayload(jobId);
        return protector.ProtectToString(buffer.WrittenSpan, protectionContext);
    }

    /// <inheritdoc />
    public async ValueTask<JsonElement> UnprotectAsync(
        string? tenantId,
        Guid jobId,
        string protectedPayload,
        CancellationToken cancellationToken
    )
    {
        var owner = GetOwner(tenantId);
        var protector = await SecretProtectorProvider.GetProtectorAsync(
            owner,
            protectedValues: [protectedPayload],
            cancellationToken
        );

        using var plaintext = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
        IBufferWriter<byte> writer = plaintext;

        var protectionContext = SecretProtectionContext.ForDispatchJobPayload(jobId);
        protector.Unprotect(protectedPayload, protectionContext, ref writer);

        var reader = new Utf8JsonReader(plaintext.WrittenSpan);
        return JsonElement.ParseValue(ref reader);
    }
}
