// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;

namespace NCode.Identity.OpenId.Integration.Tests.Bff;

/// <summary>
/// Provides the optional inputs of <see cref="BffTestHost.StartAsync"/>.
/// </summary>
internal readonly record struct BffTestHostOptions
{
    /// <summary>
    /// Gets the settings that are added after the host's default in-memory settings.
    /// </summary>
    public IReadOnlyDictionary<string, string?>? ExtraConfiguration { get; init; }

    /// <summary>
    /// Gets the queue that records the HTTP exchanges of the host's provider client.
    /// </summary>
    public ConcurrentQueue<RecordedHttpExchange>? Exchanges { get; init; }

    /// <summary>
    /// Gets a value indicating whether authentication runs before the BFF middleware, a misordered pipeline.
    /// </summary>
    public bool AuthenticateBeforeBff { get; init; }

    /// <summary>
    /// Gets the configuration source that a test reloads while the host runs.
    /// </summary>
    public IConfigurationSource? ReloadableConfiguration { get; init; }

    /// <summary>
    /// Gets the callback that registers additional services before the BFF is added.
    /// </summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    /// <summary>
    /// Gets the destination of the remote API the host maps at <see cref="BffTestHost.RemoteApiPath"/> with the user's
    /// token, or <see langword="null"/> to map none.
    /// </summary>
    public string? RemoteApiDestination { get; init; }

    /// <summary>
    /// Gets a value indicating whether the host maps a BFF API that fails at <see cref="BffTestHost.FailingApiPath"/>
    /// and answers its failure by re-executing the request for the BFF page at <see cref="BffTestHost.ErrorPagePath"/>.
    /// </summary>
    public bool UseErrorPage { get; init; }

    /// <summary>
    /// Gets a value indicating whether the host sends the BFF's browser security headers
    /// (<c>UseBffSecurityHeaders()</c>).
    /// </summary>
    public bool UseSecurityHeaders { get; init; }
}
