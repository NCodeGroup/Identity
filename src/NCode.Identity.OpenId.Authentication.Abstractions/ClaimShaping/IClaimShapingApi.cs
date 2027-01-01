// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Reads and changes the claims of one token or response for an <see cref="IClaimShaper"/>. It works over the payload
/// claims and the subject claims, and refuses to change a type in <see cref="ClaimShapingReservedClaimTypes.All"/>.
/// </summary>
// See ADR-1570.
[PublicAPI]
public interface IClaimShapingApi
{
    /// <summary>
    /// Gets the claim types of the payload and of the subject claims.
    /// </summary>
    IReadOnlyCollection<string> ClaimTypes { get; }

    /// <summary>
    /// Gets the values of a claim type: the claim value of each subject claim, then the payload value as stored, which
    /// is each element when it is a list.
    /// </summary>
    /// <param name="claimType">The claim type.</param>
    /// <param name="values">The values, which are empty when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when either holds the type; otherwise, <see langword="false"/>.</returns>
    bool TryGetValues(string claimType, out IReadOnlyList<object> values);

    /// <summary>
    /// Sets a claim type to one value, removing the type from the subject claims and the payload first.
    /// </summary>
    /// <param name="claimType">The claim type.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentException">The type is one of the
    /// <see cref="ClaimShapingReservedClaimTypes.All"/>.</exception>
    void Set(string claimType, object value);

    /// <summary>
    /// Adds a value to a claim type in the payload, making a list when the type already holds a value.
    /// </summary>
    /// <param name="claimType">The claim type.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentException">The type is one of the
    /// <see cref="ClaimShapingReservedClaimTypes.All"/>.</exception>
    void Add(string claimType, object value);

    /// <summary>
    /// Removes a claim type from the subject claims and the payload.
    /// </summary>
    /// <param name="claimType">The claim type.</param>
    /// <returns><see langword="true"/> when either held the type; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException">The type is one of the
    /// <see cref="ClaimShapingReservedClaimTypes.All"/>.</exception>
    bool Remove(string claimType);

    /// <summary>
    /// Writes each key of a JSON object as the claim <paramref name="namespace"/> followed by the key. A string becomes
    /// a string, an integral number a <see cref="long"/>, another number a <see cref="double"/>, a boolean a
    /// <see cref="bool"/>, and an array or an object the <see cref="JsonElement"/> itself; <c>null</c> writes nothing.
    /// </summary>
    /// <param name="namespace">An absolute <c>https</c> URI without a query or fragment that ends in <c>/</c>.</param>
    /// <param name="bag">The JSON object to flatten.</param>
    /// <returns>
    /// <see langword="true"/> when the bag was written; <see langword="false"/> when it isn't an object, holds more
    /// than 32 keys, holds a key outside the allowed characters, holds a number that is neither an integer nor a finite
    /// double, or is longer than 4,096 UTF-8 bytes, in which case nothing is added.
    /// </returns>
    /// <exception cref="ArgumentException">The namespace is not valid.</exception>
    bool FlattenNamespaced(string @namespace, JsonElement bag);
}
