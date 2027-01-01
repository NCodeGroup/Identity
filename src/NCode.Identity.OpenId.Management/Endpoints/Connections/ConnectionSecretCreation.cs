// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Management.Endpoints.Connections;

/// <summary>
/// The outcome of creating a connection's secret from a request: either the protected secret, ready to be stored, or
/// the response that refuses the request.
/// </summary>
internal sealed class ConnectionSecretCreation
{
    private ConnectionSecretCreation(PersistedSecret? secret, IResult? refusal)
    {
        Secret = secret;
        Refusal = refusal;
    }

    /// <summary>
    /// Creates the outcome of a request whose secret is ready to be stored.
    /// </summary>
    /// <param name="secret">The protected secret.</param>
    /// <returns>The outcome.</returns>
    public static ConnectionSecretCreation Created(PersistedSecret secret) =>
        new(secret, refusal: null);

    /// <summary>
    /// Creates the outcome of a refused request.
    /// </summary>
    /// <param name="refusal">The response that refuses the request.</param>
    /// <returns>The outcome.</returns>
    public static ConnectionSecretCreation Refused(IResult refusal) => new(secret: null, refusal);

    /// <summary>
    /// Gets a value indicating whether the request is refused.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Refusal))]
    [MemberNotNullWhen(false, nameof(Secret))]
    public bool IsRefused => Refusal is not null;

    /// <summary>
    /// Gets the protected secret, or <c>null</c> when the request is refused.
    /// </summary>
    public PersistedSecret? Secret { get; }

    /// <summary>
    /// Gets the response that refuses the request, or <c>null</c> when the secret is ready to be stored.
    /// </summary>
    public IResult? Refusal { get; }
}
