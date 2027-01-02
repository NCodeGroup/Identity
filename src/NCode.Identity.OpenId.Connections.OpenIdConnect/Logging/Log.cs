// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Logging;

/// <summary>
/// Provides source-generated, strongly-typed log messages for the
/// <c>NCode.Identity.OpenId.Connections.OpenIdConnect</c> package.
/// </summary>
[ExcludeFromCodeCoverage]
internal static partial class Log
{
    /// <summary>
    /// Logs that a connection's provider could not be used.
    /// </summary>
    /// <param name="logger">The <see cref="ILogger"/> to write to.</param>
    /// <param name="tenantId">The identifier of the tenant that owns the connection.</param>
    /// <param name="connectionName">The name of the connection.</param>
    /// <param name="reason">The reason the provider could not be used.</param>
    [LoggerMessage(
        EventId = EventIds.ProviderUnreachable,
        Level = LogLevel.Warning,
        Message = "The provider of connection '{ConnectionName}' of tenant '{TenantId}' could not be used: {Reason}."
    )]
    internal static partial void ProviderUnreachable(
        this ILogger logger,
        string tenantId,
        string connectionName,
        string reason
    );
}
