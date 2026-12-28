// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Management.Contracts.Secrets;

/// <summary>
/// Represents the request body to create a new owner's secret. The key material is generated server-side; the caller
/// never supplies it.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class CreateSecretRequest
{
    /// <summary>
    /// Gets the type of secret to generate: one of the secret types the server registers and its capabilities list,
    /// such as <c>symmetric</c>, <c>rsa</c>, <c>ecc</c> or <c>okp</c>.
    /// </summary>
    public required string SecretType { get; init; }

    /// <summary>
    /// Gets the size, in bits, of the key material to generate. With a <see cref="Curve"/>, it is the size of the keys
    /// on that curve.
    /// </summary>
    public required int KeySizeBits { get; init; }

    /// <summary>
    /// Gets the curve to generate the key on (the <c>JWK</c> <c>crv</c> name, for example <c>P-256</c> or
    /// <c>Ed25519</c>) for a secret type with curves, or <c>null</c> to leave it to the type: <c>ecc</c> then selects
    /// the one curve of its catalog whose keys are <see cref="KeySizeBits"/> and refuses a size two catalog curves
    /// share, while <c>okp</c> requires one. With an <see cref="Algorithm"/> whose curves include two of the requested
    /// size, a curve is required. A curve whose keys are not <see cref="KeySizeBits"/> in size is refused, and a secret
    /// type without curves rejects a curve.
    /// </summary>
    public string? Curve { get; init; }

    /// <summary>
    /// Gets the intended use for the secret, or <c>null</c> for any compatible use.
    /// </summary>
    public string? Use { get; init; }

    /// <summary>
    /// Gets the intended algorithm for the secret, or <c>null</c> for any compatible algorithm.
    /// </summary>
    public string? Algorithm { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the secret expires and is no longer valid.
    /// </summary>
    public required DateTimeOffset ExpiresWhen { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the secret starts to sign or encrypt, or <c>null</c> to activate it
    /// when it is created; a key published ahead of its use names a later instant. Never before the creation.
    /// </summary>
    public DateTimeOffset? ActivatesWhen { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the secret stops signing or encrypting while it still verifies or
    /// decrypts, or <c>null</c> to retire it when it expires. Never before <see cref="ActivatesWhen"/>, never after
    /// <see cref="ExpiresWhen"/>.
    /// </summary>
    public DateTimeOffset? RetiresWhen { get; init; }

    /// <summary>
    /// Gets a value indicating whether the key rolls over as itself: a successor like it is generated ahead of its
    /// retirement. Only an asymmetric key bound to an algorithm and a use opts in.
    /// </summary>
    public bool AutomaticRollover { get; init; }
}
