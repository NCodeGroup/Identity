// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Authentication;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Registration;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.ClaimShaping;

public class ClaimShapingRegistrationTests
{
    #region Scaffolding

    private sealed class NoOpShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private static (
        IServiceCollection services,
        IServiceBuilder<OpenIdAuthenticationLibrary> builder
    ) Create()
    {
        var services = new ServiceCollection();
        return (services, services.GetOrAddBuilder<OpenIdAuthenticationLibrary>());
    }

    private static ClaimShaperRegistration SingleRegistration(IServiceCollection services) =>
        Assert.IsType<ClaimShaperRegistration>(
            Assert
                .Single(
                    services,
                    descriptor => descriptor.ServiceType == typeof(ClaimShaperRegistration)
                )
                .ImplementationInstance
        );

    #endregion

    #region AddClaimShaper Tests

    [Fact]
    public void AddClaimShaper_Stages_RegistersTheShaperWithoutRelations()
    {
        var (services, builder) = Create();

        builder.AddClaimShaper<NoOpShaper>(
            "team",
            ClaimShapingStages.AccessToken,
            ClaimShapingStages.IdToken
        );

        var registration = SingleRegistration(services);
        Assert.Equal("team", registration.Name);
        Assert.Equal<IEnumerable<string>>(
            [ClaimShapingStages.AccessToken, ClaimShapingStages.IdToken],
            registration.Stages
        );
        Assert.Empty(registration.Before);
        Assert.Empty(registration.After);
        Assert.Equal(typeof(NoOpShaper), registration.ShaperType);
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(NoOpShaper));
    }

    [Fact]
    public void AddClaimShaper_Configure_SetsTheStagesAndRelations()
    {
        var (services, builder) = Create();

        builder.AddClaimShaper<NoOpShaper>(
            "badge",
            options =>
            {
                options.Stages.Add(ClaimShapingStages.AccessToken);
                options.Before.Add("audit");
                options.After.Add("tier");
            }
        );

        var registration = SingleRegistration(services);
        Assert.Equal<IEnumerable<string>>([ClaimShapingStages.AccessToken], registration.Stages);
        Assert.Equal<IEnumerable<string>>(["audit"], registration.Before);
        Assert.Equal<IEnumerable<string>>(["tier"], registration.After);
    }

    [Fact]
    public void AddClaimShaper_NoStage_Throws()
    {
        var (_, builder) = Create();

        Assert.Throws<ArgumentException>(() => builder.AddClaimShaper<NoOpShaper>("team"));
        Assert.Throws<ArgumentException>(() =>
            builder.AddClaimShaper<NoOpShaper>("team", _ => { })
        );
    }

    [Fact]
    public void AddClaimShaper_EmptyName_Throws()
    {
        var (_, builder) = Create();

        Assert.Throws<ArgumentException>(() =>
            builder.AddClaimShaper<NoOpShaper>(string.Empty, ClaimShapingStages.AccessToken)
        );
    }

    [Fact]
    public void AddClaimShaper_BlankName_Throws()
    {
        var (_, builder) = Create();

        Assert.Throws<ArgumentException>(() =>
            builder.AddClaimShaper<NoOpShaper>(" ", ClaimShapingStages.AccessToken)
        );
    }

    #endregion
}
