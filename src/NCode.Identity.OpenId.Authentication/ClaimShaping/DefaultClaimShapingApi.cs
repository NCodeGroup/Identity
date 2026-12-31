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
    private const int MaxNamespaceLength = 128;
    private const int MaxBagKeys = 32;
    private const int MaxBagBytes = 4096;

    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex BagKeyRegex();

    private IDictionary<string, object> PayloadClaims { get; }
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
