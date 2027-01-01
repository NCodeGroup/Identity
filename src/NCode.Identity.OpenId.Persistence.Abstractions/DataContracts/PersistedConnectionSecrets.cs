// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Persistence;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains the collection of secrets owned by a connection: the credentials it presents to its upstream provider and
/// the keys it decrypts with.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class PersistedConnectionSecrets
    : PersistedConnectionResource<IReadOnlyCollection<PersistedSecret>>,
        ISupportPersistedSecretCollection
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceType)]
    public override string ResourceType =>
        $"{ResourceTypePrefix}{ResourceTypes.Separator}{SecretResourceTypes.Secrets}";

    /// <inheritdoc/>
    IReadOnlyCollection<PersistedSecret> ISupportPersistedSecretCollection.Secrets => Value;
}
