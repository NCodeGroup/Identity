// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Reads and changes the claims of one token or response for an <see cref="IClaimShaper"/>. It works over the payload
/// claims and the subject claims, and refuses to change a type in <see cref="ClaimShapingReservedClaimTypes.All"/>.
/// </summary>
// See ADR-1570.
[PublicAPI]
public sealed class ClaimShapingApi
{
    private IDictionary<string, object> PayloadClaims { get; }
    private ICollection<Claim>? SubjectClaims { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ClaimShapingApi"/> class.
    /// </summary>
    /// <param name="payloadClaims">The claims of the token payload or response.</param>
    /// <param name="subjectClaims">The claims of the subject, when there are any.</param>
    public ClaimShapingApi(IDictionary<string, object> payloadClaims, ICollection<Claim>? subjectClaims = null)
    {
        ArgumentNullException.ThrowIfNull(payloadClaims);

        PayloadClaims = payloadClaims;
        SubjectClaims = subjectClaims;
    }

    /// <summary>
    /// Gets the claim types of the payload and of the subject claims.
    /// </summary>
    public IReadOnlyCollection<string> ClaimTypes
    {
        get
        {
            var types = new HashSet<string>(PayloadClaims.Keys, StringComparer.Ordinal);
            if (SubjectClaims is not null)
            {
                foreach (var claim in SubjectClaims)
                    types.Add(claim.Type);
            }

            return types;
        }
    }

    /// <summary>
    /// Gets the values of a claim type: the <see cref="Claim.Value"/> of each subject claim, then the payload value as
    /// stored, which is each element when it is a list.
    /// </summary>
    /// <param name="claimType">The claim type.</param>
    /// <param name="values">The values, which are empty when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when either holds the type; otherwise, <see langword="false"/>.</returns>
    public bool TryGetValues(string claimType, out IReadOnlyList<object> values)
    {
        ArgumentNullException.ThrowIfNull(claimType);

        var list = new List<object>();
        if (SubjectClaims is not null)
        {
            foreach (var claim in SubjectClaims)
            {
                if (string.Equals(claim.Type, claimType, StringComparison.Ordinal))
                    list.Add(claim.Value);
            }
        }

        if (PayloadClaims.TryGetValue(claimType, out var payloadValue))
        {
            if (payloadValue is string or not IEnumerable<object>)
                list.Add(payloadValue);
            else
                list.AddRange((IEnumerable<object>)payloadValue);
        }

        values = list;
        return list.Count > 0;
    }

    /// <summary>
    /// Sets a claim type to one value, removing the type from the subject claims and the payload first.
    /// </summary>
    /// <param name="claimType">The claim type.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentException">The type is one of the <see cref="ClaimShapingReservedClaimTypes.All"/>.</exception>
    public void Set(string claimType, object value)
    {
        ArgumentNullException.ThrowIfNull(claimType);
        ArgumentNullException.ThrowIfNull(value);
        ThrowIfReserved(claimType, nameof(claimType));

        RemoveCore(claimType);
        PayloadClaims[claimType] = value;
    }

    /// <summary>
    /// Adds a value to a claim type in the payload, making a list when the type already holds a value.
    /// </summary>
    /// <param name="claimType">The claim type.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentException">The type is one of the <see cref="ClaimShapingReservedClaimTypes.All"/>.</exception>
    public void Add(string claimType, object value)
    {
        ArgumentNullException.ThrowIfNull(claimType);
        ArgumentNullException.ThrowIfNull(value);
        ThrowIfReserved(claimType, nameof(claimType));

        if (!PayloadClaims.TryGetValue(claimType, out var existing))
        {
            PayloadClaims[claimType] = value;
            return;
        }

        if (existing is List<object> list)
        {
            list.Add(value);
            return;
        }

        PayloadClaims[claimType] = new List<object> { existing, value };
    }

    /// <summary>
    /// Removes a claim type from the subject claims and the payload.
    /// </summary>
    /// <param name="claimType">The claim type.</param>
    /// <returns><see langword="true"/> when either held the type; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException">The type is one of the <see cref="ClaimShapingReservedClaimTypes.All"/>.</exception>
    public bool Remove(string claimType)
    {
        ArgumentNullException.ThrowIfNull(claimType);
        ThrowIfReserved(claimType, nameof(claimType));

        return RemoveCore(claimType);
    }

    private bool RemoveCore(string claimType)
    {
        var removed = PayloadClaims.Remove(claimType);

        if (SubjectClaims is not null)
        {
            var matches = SubjectClaims
                .Where(claim => string.Equals(claim.Type, claimType, StringComparison.Ordinal))
                .ToList();

            foreach (var claim in matches)
                SubjectClaims.Remove(claim);

            removed |= matches.Count > 0;
        }

        return removed;
    }

    private static void ThrowIfReserved(string claimType, string paramName)
    {
        if (ClaimShapingReservedClaimTypes.All.Contains(claimType))
            throw new ArgumentException(
                $"The claim type '{claimType}' binds the token and cannot be changed by a claim shaper.",
                paramName
            );
    }
}
