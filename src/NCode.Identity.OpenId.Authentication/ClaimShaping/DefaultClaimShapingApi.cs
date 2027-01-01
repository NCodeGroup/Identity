// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Reads and changes the claims of one token or response for an <see cref="IClaimShaper"/>. It works over the payload
/// claims and the subject claims, and refuses to change a type in <see cref="ClaimShapingReservedClaimTypes.All"/>.
/// </summary>
// See ADR-1570.
internal sealed partial class DefaultClaimShapingApi : IClaimShapingApi
{
    /// <summary>
    /// The longest namespace, in characters, that a shaper may prefix to the claims of a bag.
    /// </summary>
    private const int MaxNamespaceLength = 128;

    /// <summary>
    /// The most keys that a bag of claims may hold.
    /// </summary>
    private const int MaxBagKeys = 32;

    /// <summary>
    /// The most bytes, in UTF-8, that a bag of claims may take.
    /// </summary>
    private const int MaxBagBytes = 4096;

    /// <summary>
    /// Matches a key of a bag: one to 64 letters, digits, underscores, periods or hyphens.
    /// </summary>
    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex BagKeyRegex();

    /// <summary>
    /// Gets the claims of the token's payload, which the shaper changes.
    /// </summary>
    private IDictionary<string, object> PayloadClaims { get; }

    /// <summary>
    /// Gets the claims of the subject, when the token carries them, which the shaper changes with the payload's.
    /// </summary>
    private ICollection<Claim>? SubjectClaims { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultClaimShapingApi"/> class.
    /// </summary>
    /// <param name="payloadClaims">The claims of the token payload or response.</param>
    /// <param name="subjectClaims">The claims of the subject, when there are any.</param>
    public DefaultClaimShapingApi(
        IDictionary<string, object> payloadClaims,
        ICollection<Claim>? subjectClaims = null
    )
    {
        ArgumentNullException.ThrowIfNull(payloadClaims);

        PayloadClaims = payloadClaims;
        SubjectClaims = subjectClaims;
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
    public void Set(string claimType, object value)
    {
        ArgumentNullException.ThrowIfNull(claimType);
        ArgumentNullException.ThrowIfNull(value);
        ThrowIfReserved(claimType, nameof(claimType));

        RemoveCore(claimType);
        PayloadClaims[claimType] = value;
    }

    /// <inheritdoc />
    public void Add(string claimType, object value)
    {
        ArgumentNullException.ThrowIfNull(claimType);
        ArgumentNullException.ThrowIfNull(value);
        ThrowIfReserved(claimType, nameof(claimType));

        var hasExisting = PayloadClaims.TryGetValue(claimType, out var existing);

        // The type is gathered into the payload so the token carries one claim of it.
        if (SubjectClaims is not null)
        {
            var matches = new List<Claim>();
            foreach (var claim in SubjectClaims)
            {
                if (string.Equals(claim.Type, claimType, StringComparison.Ordinal))
                    matches.Add(claim);
            }

            if (matches.Count > 0)
            {
                var gathered = new List<object>();
                foreach (var claim in matches)
                {
                    gathered.Add(claim.Value);
                    SubjectClaims.Remove(claim);
                }

                if (hasExisting && existing is not null)
                {
                    if (existing is not string && existing is IEnumerable<object> existingValues)
                        gathered.AddRange(existingValues);
                    else
                        gathered.Add(existing);
                }

                gathered.Add(value);
                PayloadClaims[claimType] = gathered;
                return;
            }
        }

        if (!hasExisting || existing is null)
        {
            PayloadClaims[claimType] = value;
            return;
        }

        if (existing is List<object> list)
        {
            list.Add(value);
            return;
        }

        if (existing is not string && existing is IEnumerable<object> values)
        {
            var appended = new List<object>(values) { value };
            PayloadClaims[claimType] = appended;
            return;
        }

        PayloadClaims[claimType] = new List<object> { existing, value };
    }

    /// <inheritdoc />
    public bool Remove(string claimType)
    {
        ArgumentNullException.ThrowIfNull(claimType);
        ThrowIfReserved(claimType, nameof(claimType));

        return RemoveCore(claimType);
    }

    /// <inheritdoc />
    public bool FlattenNamespaced(string @namespace, JsonElement bag)
    {
        ArgumentNullException.ThrowIfNull(@namespace);

        if (
            @namespace.Length > MaxNamespaceLength
            || !@namespace.EndsWith('/')
            || !Uri.TryCreate(@namespace, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
        )
            throw new ArgumentException(
                "The namespace must be an absolute https URI without a query or fragment that ends in '/', of at most 128 characters.",
                nameof(@namespace)
            );

        if (bag.ValueKind != JsonValueKind.Object)
            return false;

        var rawText = bag.GetRawText();
        var byteCount = SecureEncoding.UTF8.GetByteCount(rawText);
        if (byteCount > MaxBagBytes)
            return false;

        var count = 0;
        foreach (var property in bag.EnumerateObject())
        {
            if (++count > MaxBagKeys || !BagKeyRegex().IsMatch(property.Name))
                return false;

            var candidate = property.Value;
            if (
                candidate.ValueKind == JsonValueKind.Number
                && !candidate.TryGetInt64(out _)
                && !(candidate.TryGetDouble(out var real) && double.IsFinite(real))
            )
                return false;
        }

        foreach (var property in bag.EnumerateObject())
        {
            var value = property.Value;
            object? claimValue = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.TryGetInt64(out var integer)
                    ? (object)integer
                    : value.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Array or JsonValueKind.Object => value,
                _ => null,
            };

            if (claimValue is not null)
                Set(@namespace + property.Name, claimValue);
        }

        return true;
    }

    /// <summary>
    /// Removes the claims of a type from the payload and from the subject's claims.
    /// </summary>
    /// <param name="claimType">The type of the claims to remove.</param>
    /// <returns><see langword="true"/> when a claim was removed; otherwise, <see langword="false"/>.</returns>
    private bool RemoveCore(string claimType)
    {
        var removed = PayloadClaims.Remove(claimType);

        if (SubjectClaims is not null)
        {
            var matches = new List<Claim>();
            foreach (var claim in SubjectClaims)
            {
                if (string.Equals(claim.Type, claimType, StringComparison.Ordinal))
                    matches.Add(claim);
            }

            foreach (var claim in matches)
                SubjectClaims.Remove(claim);

            removed |= matches.Count > 0;
        }

        return removed;
    }

    /// <summary>
    /// Refuses a claim type that binds the token, which a shaper never changes.
    /// </summary>
    /// <param name="claimType">The type of the claim.</param>
    /// <param name="paramName">The name of the parameter that holds the claim type.</param>
    /// <exception cref="ArgumentException">The claim type is reserved.</exception>
    private static void ThrowIfReserved(string claimType, string paramName)
    {
        if (ClaimShapingReservedClaimTypes.All.Contains(claimType))
            throw new ArgumentException(
                $"The claim type '{claimType}' binds the token and cannot be changed by a claim shaper.",
                paramName
            );
    }
}
