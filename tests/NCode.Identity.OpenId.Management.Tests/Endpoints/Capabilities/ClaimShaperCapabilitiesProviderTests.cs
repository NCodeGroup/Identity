// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Management.Contracts.Capabilities;

namespace NCode.Identity.OpenId.Management.Endpoints.Capabilities;

public sealed class ClaimShaperCapabilitiesProviderTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    public void Dispose() => MockRepository.Verify();

    #region Scaffolding

    private static ClaimShaperRegistration CreateRegistration(
        string name,
        string[] stages,
        bool isRequired = false
    ) =>
        new()
        {
            Name = name,
            Stages = [.. stages],
            IsRequired = isRequired,
            ShaperType = typeof(object),
        };

    #endregion

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_RegisteredShapers_ListsEachWithItsOrderAndRequiredFlag()
    {
        var first = CreateRegistration("first", ["a", "b"]);
        var second = CreateRegistration("second", ["a"], isRequired: true);

        var mockCatalog = MockRepository.Create<IClaimShaperCatalog>();
        mockCatalog.Setup(x => x.Registrations).Returns([first, second]).Verifiable();
        mockCatalog.Setup(x => x.GetOrder("a")).Returns([second, first]).Verifiable();
        mockCatalog.Setup(x => x.GetOrder("b")).Returns([first]).Verifiable();

        var provider = new ClaimShaperCapabilitiesProvider(mockCatalog.Object);
        var capabilities = new Dictionary<string, object>();

        await provider.HandleAsync(
            new DiscoverManagementCapabilitiesCommand(
                MockRepository.Create<OpenIdContext>().Object,
                capabilities
            ),
            CancellationToken.None
        );

        var section = Assert.IsType<List<ClaimShaperCapabilityResource>>(
            capabilities[ClaimShaperCapabilitiesProvider.SectionName]
        );
        Assert.Equal(2, section.Count);

        Assert.Equal("first", section[0].Name);
        Assert.False(section[0].IsRequired);
        Assert.Equal(1, section[0].Order["a"]);
        Assert.Equal(0, section[0].Order["b"]);

        Assert.Equal("second", section[1].Name);
        Assert.True(section[1].IsRequired);
        Assert.Equal(0, section[1].Order["a"]);
    }

    #endregion
}
