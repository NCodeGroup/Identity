// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Primitives;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Messages.Parameters;

/// <summary>
/// Provides a default implementation of the <see cref="IKnownParameterCollectionProvider"/> abstraction.
/// </summary>
internal class DefaultKnownParameterCollectionProvider(
    ICollectionProviderFactory collectionProviderFactory,
    IEnumerable<ICollectionDataSource<KnownParameter>> dataSources
) : IKnownParameterCollectionProvider
{
    private ICollectionProvider<KnownParameter, IKnownParameterCollection> Inner { get; } =
        collectionProviderFactory.Create(
            items => new DefaultKnownParameterCollection(items),
            dataSources,
            owns: false
        );

    /// <inheritdoc />
    public void Dispose()
    {
        GC.SuppressFinalize(this);
        Inner.Dispose();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return Inner.DisposeAsync();
    }

    /// <inheritdoc />
    public IKnownParameterCollection Collection => Inner.Collection;

    /// <inheritdoc />
    IEnumerable<KnownParameter> ICollectionDataSource<KnownParameter>.Collection => Collection;

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => Inner.GetChangeToken();
}
