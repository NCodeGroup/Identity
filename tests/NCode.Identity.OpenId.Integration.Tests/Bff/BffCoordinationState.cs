// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;

namespace NCode.Identity.OpenId.Integration.Tests.Bff;

/// <summary>
/// The record, transaction and lease services of one in-process coordination provider, which several BFF hosts share as
/// the nodes of one cluster.
/// </summary>
/// <param name="Records">The record service.</param>
/// <param name="Transactions">The transaction service.</param>
/// <param name="Leases">The lease service.</param>
internal sealed record BffCoordinationState(
    IRecordService Records,
    ITransactionService Transactions,
    ILeaseService Leases
)
{
    /// <summary>
    /// The cluster that the host options name.
    /// </summary>
    public const string Cluster = "bff";

    /// <summary>
    /// Registers the shared services and the host options that name <see cref="Cluster"/>.
    /// </summary>
    /// <param name="serviceCollection">The service collection to register the services in.</param>
    public void AddTo(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton(Records);
        serviceCollection.AddSingleton(Transactions);
        serviceCollection.AddSingleton(Leases);
        serviceCollection.Configure<CoordinationHostOptions>(options => options.Cluster = Cluster);
    }
}
