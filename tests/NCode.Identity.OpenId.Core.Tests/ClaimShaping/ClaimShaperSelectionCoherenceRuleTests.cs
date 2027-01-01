// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Moq;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Clients.Coherence;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShaperSelectionCoherenceRuleTests : BaseTests
{
    private sealed class NoOpShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private Mock<IReadOnlySettingCollection> MockSettings { get; }

    public ClaimShaperSelectionCoherenceRuleTests()
    {
        MockSettings = CreateLooseMock<IReadOnlySettingCollection>();
    }

    #region Helpers

    private static ClaimShaperSelectionCoherenceRule CreateRule(params string[] registered) =>
        new(
            new DefaultClaimShaperCatalog(
                registered.Select(name => new ClaimShaperRegistration
                {
                    Name = name,
                    Stages = [ClaimShapingStages.AccessToken],
                    Before = [],
                    After = [],
                    ShaperType = typeof(NoOpShaper),
                })
            )
        );

    private void SetupSelection(params string[] names)
    {
        IReadOnlyCollection<string>? output = names;
        MockSettings
            .Setup(x => x.TryGetValue(OpenIdSettingKeys.ClaimShapers, out output))
            .Returns(true)
            .Verifiable();
    }

    private ClientCoherenceContext CreateContext() =>
        new() { RegisteredSettings = MockSettings.Object, EffectiveSettings = MockSettings.Object };

    #endregion

    #region FindViolations Tests

    [Fact]
    public void FindViolations_WhenTheNameIsRegistered_ReturnsEmpty()
    {
        SetupSelection("tier");

        var violations = CreateRule("tier").FindViolations(CreateContext());

        Assert.Empty(violations);
    }

    [Fact]
    public void FindViolations_WhenTheNameIsNotRegistered_ReportsOneViolationThatNamesIt()
    {
        SetupSelection("tier", "missing");

        var violations = CreateRule("tier").FindViolations(CreateContext());

        var violation = Assert.Single(violations);
        Assert.Equal(OpenIdSettingNames.ClaimShapers, violation.SettingName);
        Assert.Equal("missing", violation.Value);
        Assert.Equal(OpenIdSettingNames.ClaimShapers, violation.GoverningSettingName);
        Assert.Equal("The claim shaper 'missing' is not registered.", violation.Description);
    }

    [Fact]
    public void FindViolations_WhenTheValueIsUnset_ReturnsEmpty()
    {
        var violations = CreateRule("tier").FindViolations(CreateContext());

        Assert.Empty(violations);
    }

    #endregion
}
