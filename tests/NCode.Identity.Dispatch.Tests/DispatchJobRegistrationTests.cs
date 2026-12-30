// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Json;
using Xunit;

namespace NCode.Identity.Dispatch;

public class DispatchJobRegistrationTests
{
    private sealed record SampleJob : IDispatchJob
    {
        public required string Endpoint { get; init; }
    }

    private sealed record OtherJob : IDispatchJob;

    private sealed class SampleHandler : IDispatchJobHandler<SampleJob>
    {
        public ValueTask HandleAsync(
            SampleJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private sealed class SecondSampleHandler : IDispatchJobHandler<SampleJob>
    {
        public ValueTask HandleAsync(
            SampleJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    #region AddDispatchJobHandler Tests

    [Fact]
    public async Task AddDispatchJobHandler_RegistersTheKindAndItsHandler()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        serviceCollection.AddDispatchJobHandler<SampleJob, SampleHandler>("sample-delivery");

        await using var provider = serviceCollection.BuildServiceProvider();
        var registry = provider.GetRequiredService<IDispatchJobKindRegistry>();

        var kind = Assert.Single(registry.Kinds);
        Assert.Equal("sample-delivery", kind.Name);
        Assert.Equal(typeof(SampleJob), kind.JobType);
        Assert.Equal(DispatchJobKindOptions.DefaultTimeout, kind.Options.Timeout);
        Assert.True(registry.TryGetKind("sample-delivery", out var byName));
        Assert.Same(kind, byName);
        Assert.Same(kind, registry.GetKind(typeof(SampleJob)));
        Assert.IsType<SampleHandler>(
            Assert.Single(provider.GetServices<IDispatchJobHandler<SampleJob>>())
        );
    }

    [Fact]
    public async Task AddDispatchJobHandler_WhenCalledTwiceForOneKind_KeepsOneKindAndBothHandlers()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        serviceCollection
            .AddDispatchJobHandler<SampleJob, SampleHandler>("sample-delivery")
            .AddDispatchJobHandler<SampleJob, SecondSampleHandler>(
                "sample-delivery",
                options => options.Timeout = TimeSpan.FromSeconds(30)
            );

        await using var provider = serviceCollection.BuildServiceProvider();
        var registry = provider.GetRequiredService<IDispatchJobKindRegistry>();

        var kind = Assert.Single(registry.Kinds);
        Assert.Equal(TimeSpan.FromSeconds(30), kind.Options.Timeout);
        Assert.Equal(2, provider.GetServices<IDispatchJobHandler<SampleJob>>().Count());
    }

    #endregion

    #region AddDispatchJobKind Tests

    [Fact]
    public void AddDispatchJobKind_WhenTheNameIsTakenByAnotherJobType_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobKind<SampleJob>("sample-delivery");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            serviceCollection.AddDispatchJobKind<OtherJob>("sample-delivery")
        );

        Assert.Contains(
            "'sample-delivery' is already registered",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void AddDispatchJobKind_WhenTheJobTypeHasAnotherName_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobKind<SampleJob>("sample-delivery");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            serviceCollection.AddDispatchJobKind<SampleJob>("sample-retry")
        );

        Assert.Contains("'sample-delivery'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sample")]
    [InlineData("1sample")]
    [InlineData("sample..delivery")]
    [InlineData("sample-")]
    [InlineData("sample delivery")]
    public void AddDispatchJobKind_WhenTheNameIsNotValid_Throws(string kind)
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        var exception = Assert.Throws<ArgumentException>(() =>
            serviceCollection.AddDispatchJobKind<SampleJob>(kind)
        );

        Assert.Equal("kind", exception.ParamName);
    }

    [Fact]
    public void AddDispatchJobKind_WhenTheNameIsTooLong_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        var kind = new string('a', DispatchJobKind.MaxNameLength + 1);

        var exception = Assert.Throws<ArgumentException>(() =>
            serviceCollection.AddDispatchJobKind<SampleJob>(kind)
        );

        Assert.Equal("kind", exception.ParamName);
    }

    [Fact]
    public async Task AddDispatchJobKind_WhenTheNameIsAtTheLengthLimit_RegistersTheKind()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        var kind = new string('a', DispatchJobKind.MaxNameLength);

        serviceCollection.AddDispatchJobKind<SampleJob>(kind);

        await using var provider = serviceCollection.BuildServiceProvider();
        var registry = provider.GetRequiredService<IDispatchJobKindRegistry>();
        Assert.Equal(kind, registry.GetKind(typeof(SampleJob)).Name);
    }

    [Fact]
    public void AddDispatchJobKind_WhenTheTimeoutIsNotPositive_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        var exception = Assert.Throws<ArgumentException>(() =>
            serviceCollection.AddDispatchJobKind<SampleJob>(
                "sample-delivery",
                options => options.Timeout = TimeSpan.Zero
            )
        );

        Assert.Contains("Timeout", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddDispatchJobKind_WhenTheTimeoutIsLongerThanTheMaximum_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        var exception = Assert.Throws<ArgumentException>(() =>
            serviceCollection.AddDispatchJobKind<SampleJob>(
                "sample-delivery",
                options =>
                    options.Timeout =
                        DispatchJobKindOptions.MaxTimeout + TimeSpan.FromMilliseconds(1)
            )
        );

        Assert.Contains("Timeout", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddDispatchJobKind_WhenTheTimeoutIsTheMaximum_AppliesIt()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        serviceCollection.AddDispatchJobKind<SampleJob>(
            "sample-delivery",
            options => options.Timeout = DispatchJobKindOptions.MaxTimeout
        );

        await using var provider = serviceCollection.BuildServiceProvider();
        var kind = provider
            .GetRequiredService<IDispatchJobKindRegistry>()
            .GetKind(typeof(SampleJob));
        Assert.Equal(DispatchJobKindOptions.MaxTimeout, kind.Options.Timeout);
    }

    [Fact]
    public void AddDispatchJobKind_WhenAConcurrencyKeyHasNoLimit_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        var exception = Assert.Throws<ArgumentException>(() =>
            serviceCollection.AddDispatchJobKind<SampleJob>(
                "sample-delivery",
                options => options.ConcurrencyKey = job => ((SampleJob)job).Endpoint
            )
        );

        Assert.Contains(
            "a MaxConcurrency of 0 with a ConcurrencyKey",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void AddDispatchJobKind_WhenAConcurrencyLimitHasNoKey_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        var exception = Assert.Throws<ArgumentException>(() =>
            serviceCollection.AddDispatchJobKind<SampleJob>(
                "sample-delivery",
                options => options.MaxConcurrency = 2
            )
        );

        Assert.Contains("ConcurrencyKey", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddDispatchJobKind_WhenConfigured_AppliesTheConcurrencyDescriptor()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();

        serviceCollection.AddDispatchJobKind<SampleJob>(
            "sample-delivery",
            options =>
            {
                options.MaxConcurrency = 2;
                options.ConcurrencyKey = job => ((SampleJob)job).Endpoint;
            }
        );

        await using var provider = serviceCollection.BuildServiceProvider();
        var kind = provider
            .GetRequiredService<IDispatchJobKindRegistry>()
            .GetKind(typeof(SampleJob));
        var job = new SampleJob { Endpoint = "https://client.example" };

        Assert.Equal(2, kind.Options.MaxConcurrency);
        Assert.Equal("https://client.example", kind.Options.ConcurrencyKey?.Invoke(job));
    }

    #endregion

    #region IDispatchJobKindRegistry Tests

    [Fact]
    public async Task GetRequiredService_WhenTwoKindsShareAName_Throws()
    {
        var otherCollection = new ServiceCollection();
        otherCollection.AddDispatchJobKind<OtherJob>("sample-delivery");
        var otherKind = (DispatchJobKind)Assert.Single(otherCollection).ImplementationInstance!;
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobKind<SampleJob>("sample-delivery");
        serviceCollection.AddSingleton(otherKind);

        await using var provider = serviceCollection.BuildServiceProvider();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<IDispatchJobKindRegistry>()
        );
        Assert.Equal(
            "More than one dispatch job kind is registered under the name 'sample-delivery'.",
            exception.Message
        );
    }

    [Fact]
    public async Task GetRequiredService_WhenTwoKindsShareAJobType_Throws()
    {
        var otherCollection = new ServiceCollection();
        otherCollection.AddDispatchJobKind<SampleJob>("sample-retry");
        var otherKind = (DispatchJobKind)Assert.Single(otherCollection).ImplementationInstance!;
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobKind<SampleJob>("sample-delivery");
        serviceCollection.AddSingleton(otherKind);

        await using var provider = serviceCollection.BuildServiceProvider();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<IDispatchJobKindRegistry>()
        );
        Assert.Equal(
            $"More than one dispatch job kind is registered for the job type '{typeof(SampleJob)}'.",
            exception.Message
        );
    }

    [Fact]
    public async Task GetKind_WhenTheJobTypeIsNotRegistered_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobKind<SampleJob>("sample-delivery");

        await using var provider = serviceCollection.BuildServiceProvider();
        var registry = provider.GetRequiredService<IDispatchJobKindRegistry>();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            registry.GetKind(typeof(OtherJob))
        );

        Assert.Contains(nameof(OtherJob), exception.Message, StringComparison.Ordinal);
        Assert.False(registry.TryGetKind("other-delivery", out _));
    }

    #endregion

    #region Serialize Tests

    [Fact]
    public async Task Serialize_ThenDeserialize_ReturnsAnEqualJob()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddPersistedPayloadSerializer();
        serviceCollection.AddDispatchJobKind<SampleJob>("sample-delivery");

        await using var provider = serviceCollection.BuildServiceProvider();
        var serializer = provider.GetRequiredService<IPersistedPayloadSerializer>();
        var kind = provider
            .GetRequiredService<IDispatchJobKindRegistry>()
            .GetKind(typeof(SampleJob));
        var job = new SampleJob { Endpoint = "https://client.example" };

        var payload = kind.Serialize(job, serializer);
        var roundTripped = kind.Deserialize(payload, serializer);

        Assert.Equal(job, roundTripped);
    }

    [Fact]
    public async Task Serialize_WhenTheJobIsOfAnotherType_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddPersistedPayloadSerializer();
        serviceCollection.AddDispatchJobKind<SampleJob>("sample-delivery");

        await using var provider = serviceCollection.BuildServiceProvider();
        var serializer = provider.GetRequiredService<IPersistedPayloadSerializer>();
        var kind = provider
            .GetRequiredService<IDispatchJobKindRegistry>()
            .GetKind(typeof(SampleJob));

        Assert.Throws<ArgumentException>(() => kind.Serialize(new OtherJob(), serializer));
    }

    [Fact]
    public async Task Deserialize_WhenThePayloadIsNotAnEnvelope_Throws()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddPersistedPayloadSerializer();
        serviceCollection.AddDispatchJobKind<SampleJob>("sample-delivery");

        await using var provider = serviceCollection.BuildServiceProvider();
        var serializer = provider.GetRequiredService<IPersistedPayloadSerializer>();
        var kind = provider
            .GetRequiredService<IDispatchJobKindRegistry>()
            .GetKind(typeof(SampleJob));
        var payload = JsonElement.Parse("""{"endpoint":"https://client.example"}""");

        Assert.Throws<JsonException>(() => kind.Deserialize(payload, serializer));
    }

    #endregion
}
