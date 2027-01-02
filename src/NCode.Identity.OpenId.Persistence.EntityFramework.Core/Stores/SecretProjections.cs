// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core.Entities;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Secrets;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Core.Stores;

/// <summary>
/// Contains the projections of a secret that the stores of every owner of secrets select.
/// </summary>
// See ADR-1080.
internal static class SecretProjections
{
    /// <summary>
    /// Gets the columns that a reader that shows a secret's metadata reads. The query returns neither the stored value
    /// nor the public half. Of a remote key's value, the reference <c>{Provider}:{KeyId}</c>, it returns the provider's
    /// name, which the database reads from it, and <c>null</c> for a value without a provider or a key identifier.
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1866:Use char overload",
        Justification = "Npgsql can't translate string.IndexOf(char), which SQLite can."
    )]
    public static Expression<Func<SecretEntity, SecretMetadataProjection>> Metadata { get; } =
        secret => new SecretMetadataProjection
        {
            SecretId = secret.SecretId,
            KeyId = secret.KeyId,
            ConcurrencyToken = secret.ConcurrencyToken,
            Use = secret.Use,
            Algorithm = secret.Algorithm,
            CreatedWhen = secret.CreatedWhen,
            ActivatesWhen = secret.ActivatesWhen,
            RetiresWhen = secret.RetiresWhen,
            ExpiresWhen = secret.ExpiresWhen,
            SecretType = secret.SecretType,
            SecretEncoding = secret.SecretEncoding,
            ManagedBy = secret.ManagedBy,
            KeySizeBits = secret.KeySizeBits,
            RemoteKeyProvider =
                secret.SecretEncoding == SecretEncodings.Remote
                && secret.EncodedValue.IndexOf(":") > 0
                && secret.EncodedValue.IndexOf(":") < secret.EncodedValue.Length - 1
                    ? secret.EncodedValue.Substring(0, secret.EncodedValue.IndexOf(":"))
                    : null,
        };
}
