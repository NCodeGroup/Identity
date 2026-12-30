// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.Secrets.KeyWrapping;

namespace NCode.Identity.Secrets.Persistence.Options;

/// <summary>
/// Contains the options that configure how stored secrets are protected, bound from the
/// <see cref="DefaultSectionName"/> configuration section. Each root key provider binds its own options from a child of
/// the <c>RootKeyProviders</c> section, and each remote key provider from a child of the <c>RemoteKeyProviders</c>
/// section, so the options a provider needs are not part of this type.
/// </summary>
// See ADR-1235.
[PublicAPI]
public sealed class SecretProtectionOptions
{
    /// <summary>
    /// Gets the name of the configuration section the options are bound from.
    /// </summary>
    public const string DefaultSectionName = "SecretProtection";

    /// <summary>
    /// Gets or sets the name of the root key provider that protects the master keys, for example
    /// <see cref="KeyWrapperNames.Ephemeral"/>, <see cref="KeyWrapperNames.Local"/>, the name of a registered key
    /// management service such as <c>aws-kms</c>, <c>azure-key-vault</c> or <c>google-cloud-kms</c>, or the name of any
    /// other registered provider. It is required: no provider is selected by default, and a host that leaves it unset
    /// does not start. The ephemeral provider keeps a random key in memory, so every restart makes the stored secrets
    /// unreadable: it suits only local development and tests, and a host without <c>LocalDevelopment:Enabled</c>
    /// refuses it.
    /// </summary>
    public string? RootKeyProvider { get; set; }

    /// <summary>
    /// Gets or sets the identifier of the root key when <see cref="RootKeyProvider"/> names a key management service,
    /// in the form that service uses: the ARN of an AWS KMS key or alias, the identifier of an Azure Key Vault key, or
    /// the name of a Google Cloud KMS crypto key. It is required for such a provider and refused for a provider that
    /// holds its own key, such as <see cref="KeyWrapperNames.Local"/>, so a setting is never silently ignored.
    /// </summary>
    // See ADR-1260.
    public string? RootKeyId { get; set; }

    /// <summary>
    /// Gets or sets the options for the offline recovery key that every master key is additionally wrapped under.
    /// </summary>
    public RecoveryKeyOptions Recovery { get; set; } = new();

    /// <summary>
    /// Gets or sets the options for the lifecycle of master keys: rotation, refresh, retirement and destruction.
    /// </summary>
    public MasterKeyOptions MasterKeys { get; set; } = new();

    /// <summary>
    /// Gets or sets the options for the root keys that owners bring: which key wrappers an owner may choose and how
    /// often its key is validated.
    /// </summary>
    // See ADR-1414.
    public OwnerRootKeyOptions OwnerRootKeys { get; set; } = new();

    /// <summary>
    /// Gets or sets the options for the keys held in a key management service: the deployment name and the sweep that
    /// destroys the keys that no stored secret names.
    /// </summary>
    // See ADR-1478.
    public RemoteKeyOptions RemoteKeys { get; set; } = new();
}
