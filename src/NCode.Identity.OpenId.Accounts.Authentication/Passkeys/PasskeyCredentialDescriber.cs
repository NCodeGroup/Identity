// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Accounts.Authentication.Passkeys;

/// <summary>
/// Provides the describer of the passkeys, which tells whether a passkey is registered for another address of the
/// tenant.
/// </summary>
// See ADR-1566.
internal sealed class PasskeyCredentialDescriber(IPersistedPayloadSerializer payloadSerializer)
    : ILocalAccountCredentialDescriber
{
    /// <summary>
    /// Gets the serializer of the data a credential stores.
    /// </summary>
    private IPersistedPayloadSerializer PayloadSerializer { get; } = payloadSerializer;

    /// <inheritdoc />
    public string Kind => SecondFactorKinds.Passkey;

    /// <inheritdoc />
    public LocalAccountCredentialState Describe(
        OpenIdContext openIdContext,
        PersistedLocalAccountCredential credential
    )
    {
        var data = PayloadSerializer.Deserialize<PasskeyCredentialData>(
            credential.Data,
            PasskeyJsonContext.Default.Options
        );
        var relyingPartyId = PasskeyRelyingParties.TryCreate(openIdContext, out var relyingParty)
            ? relyingParty.Id
            : null;
        return new LocalAccountCredentialState
        {
            IsRegisteredElsewhere = !string.Equals(
                data.RelyingPartyId,
                relyingPartyId,
                StringComparison.Ordinal
            ),
        };
    }
}
