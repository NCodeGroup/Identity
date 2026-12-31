// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Management.Contracts.Clients;

/// <summary>
/// Represents the REST resource for the claim shapers that apply to an OpenID Client: the registered shapers its
/// effective <c>claim_shapers</c> selection names, and those that are required, at each stage they run at.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ClientClaimShapersResource
{
    /// <summary>
    /// Gets the names of the shapers that apply, in the order they run, by stage name.
    /// </summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> Stages { get; init; }
}
