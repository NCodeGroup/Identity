// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;

/// <summary>
/// Provides the describer of the sets of recovery codes, which counts the codes a set has left.
/// </summary>
// See ADR-1566.
internal sealed class RecoveryCodeCredentialDescriber(IPersistedPayloadSerializer payloadSerializer)
    : ILocalAccountCredentialDescriber
{
    /// <summary>
    /// Gets the serializer of the data a credential stores.
    /// </summary>
    private IPersistedPayloadSerializer PayloadSerializer { get; } = payloadSerializer;

    /// <inheritdoc />
    public string Kind => SecondFactorKinds.RecoveryCode;

    /// <inheritdoc />
    public LocalAccountCredentialState Describe(
        OpenIdContext openIdContext,
        PersistedLocalAccountCredential credential
    )
    {
        var data = PayloadSerializer.Deserialize<RecoveryCodeData>(
            credential.Data,
            RecoveryCodeJsonContext.Default.Options
        );
        return new LocalAccountCredentialState { RemainingCodes = data.Hashes.Count };
    }
}
