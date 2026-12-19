// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.LiveCollections;

namespace NCode.Identity.Settings;

/// <summary>
/// Provides a default implementation for the <see cref="IReadOnlySettingCollectionProvider"/> interface.
/// </summary>
internal class ReadOnlySettingCollectionProvider(
    ISettingDescriptorCollectionProvider settingDescriptorCollectionProvider,
    IEnumerable<ICollectionDataSource<Setting>> dataSources,
    bool owns = false
)
    : BaseCollectionProvider<Setting, IReadOnlySettingCollection>(dataSources, owns),
        IReadOnlySettingCollectionProvider
{
    private ISettingDescriptorCollectionProvider SettingDescriptorCollectionProvider { get; } =
        settingDescriptorCollectionProvider;

    /// <inheritdoc />
    protected override IReadOnlySettingCollection CreateCollection(IEnumerable<Setting> items)
    {
        var mergedItems = Merge(items);
        return new DefaultSettingCollection(SettingDescriptorCollectionProvider, mergedItems);
    }

    // The items arrive as the sources' items in source order, so a later source's setting merges over an earlier one's.
    private static IEnumerable<Setting> Merge(IEnumerable<Setting> items)
    {
        var results = new Dictionary<string, Setting>(StringComparer.Ordinal);

        // TL;DR: Full Outer Join

        foreach (var nextSetting in items)
        {
            var baseDescriptor = nextSetting.Descriptor;
            var settingName = baseDescriptor.Name;

            if (results.TryGetValue(settingName, out var previousSetting))
            {
                var mergedSetting = baseDescriptor.Merge(previousSetting, nextSetting);
                results[settingName] = mergedSetting;
            }
            else
            {
                results.Add(settingName, nextSetting);
            }
        }

        return results.Values.AsEnumerable();
    }
}
