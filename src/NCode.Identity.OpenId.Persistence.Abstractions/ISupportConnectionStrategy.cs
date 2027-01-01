// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Persistence;

/// <summary>
/// Represents a resource or a projection that names a connection, its strategy and the options that the strategy reads.
/// </summary>
[PublicAPI]
public interface ISupportConnectionStrategy : ISupportConnectionId
{
    /// <summary>
    /// Gets the name of the connection, which is unique per tenant.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the name of the connection's strategy.
    /// </summary>
    string Strategy { get; }

    /// <summary>
    /// Gets the JSON object of strategy options, which never holds a credential.
    /// </summary>
    JsonElement Options { get; }
}
