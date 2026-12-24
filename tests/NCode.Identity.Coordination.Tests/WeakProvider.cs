// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;

namespace NCode.Identity.Coordination.Tests;

/// <summary>
/// A provider that supports every primitive but keeps only <see cref="Guarantees.Volatile"/>, so the composition
/// refuses each need that requires a stronger guarantee.
/// </summary>
internal sealed class WeakProvider : ICoordinationProvider
{
    public const string Name = "weak";

    public ProviderDeclaration Declaration { get; } = CreateDeclaration();

    private static ProviderDeclaration CreateDeclaration()
    {
        var primitives = Primitives.All.Select(x =>
            PrimitiveSupport.Supported(x, Guarantees.Volatile)
        );
        return new ProviderDeclaration(Name, primitives);
    }

    public object? GetPrimitiveService(Type serviceType) => null;

    public ValueTask ProbeAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
