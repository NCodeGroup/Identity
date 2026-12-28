// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Primitives;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Messages.Parameters;

/// <summary>
/// Provides the default implementation for a data source collection of <see cref="KnownParameter"/> instances supported
/// by this library.
/// </summary>
internal class DefaultCommonParameterDataSource : ICollectionDataSource<KnownParameter>
{
    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<KnownParameter> Collection
    {
        get
        {
            var type = typeof(OpenIdCommonParameters);

            var fromFields = type.GetFields()
                .Where(x => typeof(KnownParameter).IsAssignableFrom(x.FieldType))
                .Select(x => x.GetValue(null))
                .OfType<KnownParameter>();

            var fromProperties = type.GetProperties()
                .Where(x => typeof(KnownParameter).IsAssignableFrom(x.PropertyType) && x.CanRead)
                .Select(x => x.GetValue(null))
                .OfType<KnownParameter>();

            return fromFields.Concat(fromProperties);
        }
    }
}
