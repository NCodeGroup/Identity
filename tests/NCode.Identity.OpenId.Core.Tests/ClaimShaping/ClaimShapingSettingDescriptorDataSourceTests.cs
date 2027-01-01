// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public sealed class ClaimShapingSettingDescriptorDataSourceTests
{
    private sealed class NoOpShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    #region Collection Property Tests

    [Fact]
    public void Collection_ClaimShapers_AcceptsRegisteredNamesAndRefusesOthers()
    {
        var catalog = new DefaultClaimShaperCatalog([
            new ClaimShaperRegistration
            {
                Name = "badge",
                Stages = [ClaimShapingStages.AccessToken],
                ShaperType = typeof(NoOpShaper),
            },
        ]);
        var dataSource = new ClaimShapingSettingDescriptorDataSource(catalog);

        var descriptor = Assert.IsType<SettingDescriptor<IReadOnlyCollection<string>>>(
            Assert.Single(dataSource.Collection)
        );

        Assert.True(descriptor.Rule.TryValidate(["badge"], out _));
        Assert.False(descriptor.Rule.TryValidate(["unknown"], out var failure));
        Assert.False(string.IsNullOrEmpty(failure));
    }

    #endregion
}
