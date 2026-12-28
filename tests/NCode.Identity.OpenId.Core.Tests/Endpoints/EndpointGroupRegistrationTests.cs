// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Registration.AspNetCore;
using NCode.Registration;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints;

public class EndpointGroupRegistrationTests
{
    #region AddEndpointGroup Tests

    [Fact]
    public void AddEndpointGroup_TheSameTypeTwice_RegistersAndConfiguresOneRootGroup()
    {
        var serviceCollection = new ServiceCollection();
        var builder = serviceCollection.NewBuilder<TestLibrary>();

        builder.AddEndpointGroup<TestRootGroup>();
        builder.AddEndpointGroup<TestRootGroup>();

        var roots = serviceCollection.Where(descriptor =>
            descriptor.ServiceType == typeof(IEndpointGroup) && !descriptor.IsKeyedService
        );
        Assert.IsType<TestRootGroup>(Assert.Single(roots).ImplementationInstance);
        Assert.Single(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(Configured)
        );
    }

    [Fact]
    public void AddEndpointGroup_TwoTypes_RegistersBothRootGroups()
    {
        var serviceCollection = new ServiceCollection();
        var builder = serviceCollection.NewBuilder<TestLibrary>();

        builder.AddEndpointGroup<TestRootGroup>();
        builder.AddEndpointGroup<OtherRootGroup>();

        var roots = serviceCollection.Where(descriptor =>
            descriptor.ServiceType == typeof(IEndpointGroup) && !descriptor.IsKeyedService
        );
        Assert.Equal(2, roots.Count());
    }

    #endregion

    #region AddGroup Tests

    [Fact]
    public void AddGroup_TheSameTypeTwiceUnderOneGroup_RegistersOneChildGroup()
    {
        var serviceCollection = new ServiceCollection();
        var builder = serviceCollection.NewBuilder<TestLibrary>();

        builder.AddEndpointGroup<TestRootGroup>();

        var children = serviceCollection.Where(descriptor =>
            descriptor.ServiceType == typeof(IEndpointGroup)
            && descriptor.IsKeyedService
            && Equals(descriptor.ServiceKey, TestRootGroup.GroupName)
        );
        Assert.IsType<TestChildGroup>(Assert.Single(children).KeyedImplementationInstance);
    }

    #endregion

    private readonly struct TestLibrary : IRegistrationMarker<TestLibrary>;

    private sealed class Configured;

    private sealed class TestRootGroup : IEndpointGroup
    {
        public const string GroupName = "test-root";

        public string Name => GroupName;

        public RoutePattern GetPrefix(IServiceProvider serviceProvider) =>
            RoutePatternFactory.Parse("/test");

        public void ConfigureServices(IEndpointGroupBuilder builder)
        {
            // A plain Add, so a second run of this method would show as a second registration.
            builder.ServiceCollection.AddSingleton(new Configured());
            builder.AddGroup<TestChildGroup>();
            builder.AddGroup<TestChildGroup>();
        }
    }

    private sealed class OtherRootGroup : IEndpointGroup
    {
        public string Name => "other-root";

        public RoutePattern GetPrefix(IServiceProvider serviceProvider) =>
            RoutePatternFactory.Parse("/other");
    }

    private sealed class TestChildGroup : IEndpointGroup
    {
        public string Name => "test-child";

        public RoutePattern GetPrefix(IServiceProvider serviceProvider) =>
            RoutePatternFactory.Parse("/child");
    }
}
