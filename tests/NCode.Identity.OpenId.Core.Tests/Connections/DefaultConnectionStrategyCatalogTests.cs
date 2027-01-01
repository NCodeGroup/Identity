// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class DefaultConnectionStrategyCatalogTests
{
    private sealed class TestStrategy(string name) : IConnectionStrategy
    {
        public string Name { get; } = name;

        public string SignInMethod { get; init; } = ConnectionSignInMethods.Password;

        public IReadOnlyCollection<string> CredentialOptions { get; init; } = [];

        public string? IssuerOption { get; init; }

        public string? ValidateOptions(
            JsonElement options,
            IReadOnlySettingCollection tenantSettings
        ) => null;

        public string? ValidateOptionsChange(
            JsonElement current,
            JsonElement proposed,
            bool hasDependents
        ) => null;
    }

    private sealed class TestRedirectStrategy(string name) : IRedirectConnectionStrategy
    {
        public string Name { get; } = name;

        public string SignInMethod => ConnectionSignInMethods.Redirect;

        public IReadOnlyCollection<string> CredentialOptions => [];

        public string? IssuerOption => null;

        public string StateParameterName => "state";

        public bool AcceptsFormPost => false;

        public string? ValidateOptions(
            JsonElement options,
            IReadOnlySettingCollection tenantSettings
        ) => null;

        public string? ValidateOptionsChange(
            JsonElement current,
            JsonElement proposed,
            bool hasDependents
        ) => null;

        public ValueTask<RedirectSignInStart> BeginAsync(
            RedirectSignInBeginContext context,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public ValueTask<RedirectSignInResult> CompleteAsync(
            RedirectSignInCompleteContext context,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }

    [Fact]
    public void TryGetStrategy_WhenRegistered_ReturnsTheStrategy()
    {
        var strategy = new TestStrategy("local");
        var catalog = new DefaultConnectionStrategyCatalog([strategy]);

        var found = catalog.TryGetStrategy("local", out var result);

        Assert.True(found);
        Assert.Same(strategy, result);
    }

    [Fact]
    public void TryGetStrategy_WhenNotRegisteredOrEmpty_ReturnsFalse()
    {
        var catalog = new DefaultConnectionStrategyCatalog([new TestStrategy("local")]);

        Assert.False(catalog.TryGetStrategy("other", out _));
        Assert.False(catalog.TryGetStrategy("", out _));
    }

    [Fact]
    public void Strategies_ListsEveryRegisteredStrategy()
    {
        var first = new TestStrategy("local");
        var second = new TestStrategy("corp");
        var catalog = new DefaultConnectionStrategyCatalog([first, second]);

        Assert.Equal(2, catalog.Strategies.Count);
        Assert.Contains(first, catalog.Strategies);
        Assert.Contains(second, catalog.Strategies);
    }

    [Fact]
    public void Constructor_WhenNameIsRegisteredTwice_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultConnectionStrategyCatalog([
                new TestStrategy("local"),
                new TestStrategy("local"),
            ])
        );

        Assert.Contains("'local'", exception.Message);
    }

    [Fact]
    public void Constructor_WhenStrategyHasNoName_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultConnectionStrategyCatalog([new TestStrategy("")])
        );

        Assert.Contains(nameof(TestStrategy), exception.Message);
    }

    [Fact]
    public void Constructor_WhenStrategyNameIsWhitespace_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new DefaultConnectionStrategyCatalog([new TestStrategy("  ")])
        );
    }

    [Fact]
    public void Constructor_WhenTheCredentialOptionsNameTheIssuer_RegistersTheStrategy()
    {
        var strategy = new TestStrategy("corp")
        {
            CredentialOptions = ["issuer", "client_id"],
            IssuerOption = "issuer",
        };

        var catalog = new DefaultConnectionStrategyCatalog([strategy]);

        Assert.Same(strategy, Assert.Single(catalog.Strategies));
    }

    [Fact]
    public void Constructor_WhenAStrategyWithoutCredentialsNamesItsIssuer_RegistersTheStrategy()
    {
        var strategy = new TestStrategy("corp") { IssuerOption = "issuer" };

        var catalog = new DefaultConnectionStrategyCatalog([strategy]);

        Assert.Same(strategy, Assert.Single(catalog.Strategies));
    }

    [Theory]
    [InlineData("issuer", "issuer", "have a blank or repeated member 'issuer'.")]
    [InlineData("issuer", " ", "have a blank or repeated member ' '.")]
    [InlineData(
        "client_id",
        "client_authentication_method",
        "leave out its issuer option 'issuer'."
    )]
    public void Constructor_WhenTheCredentialOptionsAreInvalid_Throws(
        string first,
        string second,
        string reason
    )
    {
        var strategy = new TestStrategy("corp")
        {
            CredentialOptions = [first, second],
            IssuerOption = "issuer",
        };

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultConnectionStrategyCatalog([strategy])
        );

        Assert.Equal(
            $"The credential options of the connection strategy 'corp' {reason}",
            exception.Message
        );
    }

    [Fact]
    public void Strategies_WhenARedirectStrategyLacksTheSeam_Throws()
    {
        var strategy = new TestStrategy("upstream")
        {
            SignInMethod = ConnectionSignInMethods.Redirect,
        };

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new DefaultConnectionStrategyCatalog([strategy])
        );

        Assert.Equal(
            "The connection strategy 'upstream' declares the sign-in method 'redirect' without implementing IRedirectConnectionStrategy.",
            exception.Message
        );
    }

    [Fact]
    public void Strategies_WhenARedirectStrategyImplementsTheSeam_IndexesIt()
    {
        var strategy = new TestRedirectStrategy("upstream");

        var catalog = new DefaultConnectionStrategyCatalog([strategy]);

        Assert.Same(strategy, Assert.Single(catalog.Strategies));
    }

    [Fact]
    public async Task StartAsync_WhenNameIsRegisteredTwice_Throws()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConnectionStrategy>(new TestStrategy("local"));
        services.AddSingleton<IConnectionStrategy>(new TestStrategy("local"));
        services.AddSingleton<IConnectionStrategyCatalog, DefaultConnectionStrategyCatalog>();
        services.AddSingleton<IHostedService, DefaultConnectionStrategyCatalogWarmup>();
        await using var provider = services.BuildServiceProvider();

        var warmups = provider.GetServices<IHostedService>();

        foreach (var warmup in warmups)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                warmup.StartAsync(CancellationToken.None)
            );
        }
    }
}
