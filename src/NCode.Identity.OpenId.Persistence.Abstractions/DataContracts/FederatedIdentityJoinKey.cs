// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains the join key of a federated identity, which the linking policy matches to attach a new identity to an
/// existing principal: a value, qualified by the kind of thing it identifies. Two keys match only when both their kinds
/// and their values do, so a value read as an email address never matches the same text read as an employee number.
/// </summary>
/// <param name="Kind">The kind of the key, compared ordinally. The kinds are an open vocabulary: the default linking
/// policy uses the name of the claim it read the value from, such as <c>email</c>.</param>
/// <param name="Value">The value of the key, such as a verified email address, which a store matches without regard to
/// case.</param>
// See ADR-1035.
[PublicAPI]
public readonly record struct FederatedIdentityJoinKey(
    [property: MaxLength(OpenIdMaxLengths.JoinKeyKind)] string Kind,
    [property: MaxLength(OpenIdMaxLengths.JoinKey)] string Value
);
