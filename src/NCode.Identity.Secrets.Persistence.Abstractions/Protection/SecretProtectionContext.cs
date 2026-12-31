// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Secrets.Persistence.Protection;

/// <summary>
/// Identifies what a protected value is for by the purpose of the value and the identifier of the item that the value
/// belongs to. A value can only be unprotected with the same context that it was protected with.
/// </summary>
// See ADR-1235.
[PublicAPI]
public readonly record struct SecretProtectionContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SecretProtectionContext"/> struct.
    /// </summary>
    /// <param name="purpose">The purpose of the value, such as one of the values in
    /// <see cref="SecretProtectionPurposes"/>.</param>
    /// <param name="itemId">The identifier of the item that the value belongs to.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="purpose"/> or <paramref name="itemId"/> is <see langword="null"/>, empty or
    /// whitespace.
    /// </exception>
    public SecretProtectionContext(string purpose, string itemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);

        Purpose = purpose;
        ItemId = itemId;
    }

    /// <summary>
    /// Gets the purpose of the value, such as one of the values in <see cref="SecretProtectionPurposes"/>.
    /// </summary>
    public string Purpose { get; }

    /// <summary>
    /// Gets the identifier of the item that the value belongs to.
    /// </summary>
    public string ItemId { get; }

    /// <summary>
    /// Creates the context for the private or symmetric key material of a single persisted secret.
    /// </summary>
    /// <param name="secretId">The identifier of the persisted secret.</param>
    /// <returns>The <see cref="SecretProtectionContext"/> for the persisted secret.</returns>
    public static SecretProtectionContext ForPersistedSecret(string secretId) =>
        new(SecretProtectionPurposes.PersistedSecret, secretId);

    /// <summary>
    /// Creates the context for the payload of a single persisted grant. The item identifier is the hashed key of the
    /// grant.
    /// </summary>
    /// <param name="hashedKey">The hashed key of the grant.</param>
    /// <returns>The <see cref="SecretProtectionContext"/> for the grant payload.</returns>
    public static SecretProtectionContext ForGrantPayload(string hashedKey) =>
        new(SecretProtectionPurposes.GrantPayload, hashedKey);

    /// <summary>
    /// Creates the context for the signing secret of a single audit stream. The item identifier is the identifier of
    /// the signing secret.
    /// </summary>
    /// <param name="secretId">The identifier of the audit stream's signing secret.</param>
    /// <returns>The <see cref="SecretProtectionContext"/> for the audit stream's signing secret.</returns>
    // See ADR-1534.
    public static SecretProtectionContext ForAuditStreamSigningSecret(string secretId) =>
        new(SecretProtectionPurposes.AuditStreamSigningSecret, secretId);

    /// <summary>
    /// Creates the context for the payload of a single dispatched job. The item identifier is the identifier of the
    /// job.
    /// </summary>
    /// <param name="jobId">The identifier of the dispatched job.</param>
    /// <returns>The <see cref="SecretProtectionContext"/> for the payload of the dispatched job.</returns>
    // See ADR-1558.
    public static SecretProtectionContext ForDispatchJobPayload(Guid jobId)
    {
        var itemId = jobId.ToString("D");
        return new SecretProtectionContext(SecretProtectionPurposes.DispatchJobPayload, itemId);
    }

    /// <summary>
    /// Creates the context for the secret of a single local account credential. The item names the account that holds
    /// the credential, the credential's kind and its identifier, so an envelope moved to another account, kind or
    /// credential does not unprotect.
    /// </summary>
    /// <param name="localAccountId">The identifier of the local account that holds the credential.</param>
    /// <param name="kind">The kind of the account credential.</param>
    /// <param name="credentialId">The identifier of the account credential.</param>
    /// <returns>The <see cref="SecretProtectionContext"/> for the secret of the account credential.</returns>
    // See ADR-1566.
    public static SecretProtectionContext ForAccountCredential(
        string localAccountId,
        string kind,
        string credentialId
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localAccountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);

        var itemId =
            $"{localAccountId.Length}:{localAccountId}|{kind.Length}:{kind}|{credentialId}";
        return new SecretProtectionContext(SecretProtectionPurposes.AccountCredential, itemId);
    }
}
