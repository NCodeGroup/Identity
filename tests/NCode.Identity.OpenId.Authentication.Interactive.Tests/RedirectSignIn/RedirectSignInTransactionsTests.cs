// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Interactive.RedirectSignIn;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests.RedirectSignIn;

public class RedirectSignInTransactionsTests : IAsyncDisposable
{
    private const string TenantId = "tenant-a";

    private FakeTimeProvider Time { get; } =
        new(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private ServiceProvider Services { get; }
    private RedirectSignInTransactions Transactions { get; }

    public RedirectSignInTransactionsTests()
    {
        Services = SingleNodeCoordination.CreateServiceProvider(Time);
        var recordService = Services.GetRequiredService<IRecordService>();
        Transactions = new RedirectSignInTransactions(
            recordService,
            SingleNodeCoordination.CreateHostOptions(),
            Time
        );
    }

    public ValueTask DisposeAsync() => Services.DisposeAsync();

    private static RedirectSignInTransaction CreateTransaction()
    {
        var kept = JsonElement.Parse("""{"second_factor":"code"}""");
        return new RedirectSignInTransaction("connection-1", "/return", "en", kept);
    }

    #region TakeAsync Tests

    [Fact]
    public async Task TakeAsync_WhenStored_ReturnsTheTransactionOnce()
    {
        var state = RedirectSignInTransactions.CreateState();
        var secret = RedirectSignInTransactions.CreateBrowserSecret();
        await Transactions.StoreAsync(
            TenantId,
            state,
            secret,
            CreateTransaction(),
            Time.GetUtcNow().AddMinutes(15),
            CancellationToken.None
        );

        var first = await Transactions.TakeAsync(TenantId, state, secret, CancellationToken.None);
        var second = await Transactions.TakeAsync(TenantId, state, secret, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal("connection-1", first.ConnectionId);
        Assert.Equal("/return", first.ReturnUrl);
        Assert.Equal("en", first.LanguageTag);
        Assert.Equal("code", first.KeptState.GetProperty("second_factor").GetString());
        Assert.Null(second);
    }

    [Fact]
    public async Task TakeAsync_WhenTheBrowserSecretDiffers_ReturnsNullAndSpendsTheRecord()
    {
        var state = RedirectSignInTransactions.CreateState();
        var secret = RedirectSignInTransactions.CreateBrowserSecret();
        await Transactions.StoreAsync(
            TenantId,
            state,
            secret,
            CreateTransaction(),
            Time.GetUtcNow().AddMinutes(15),
            CancellationToken.None
        );

        var other = RedirectSignInTransactions.CreateBrowserSecret();
        var wrong = await Transactions.TakeAsync(TenantId, state, other, CancellationToken.None);
        var right = await Transactions.TakeAsync(TenantId, state, secret, CancellationToken.None);

        Assert.Null(wrong);
        Assert.Null(right);
    }

    [Fact]
    public async Task TakeAsync_WhenExpired_ReturnsNull()
    {
        var state = RedirectSignInTransactions.CreateState();
        var secret = RedirectSignInTransactions.CreateBrowserSecret();
        await Transactions.StoreAsync(
            TenantId,
            state,
            secret,
            CreateTransaction(),
            Time.GetUtcNow().AddMinutes(15),
            CancellationToken.None
        );

        Time.Advance(TimeSpan.FromMinutes(16));
        var taken = await Transactions.TakeAsync(TenantId, state, secret, CancellationToken.None);

        Assert.Null(taken);
    }

    [Fact]
    public async Task TakeAsync_WhenUnknown_ReturnsNull()
    {
        var state = RedirectSignInTransactions.CreateState();
        var secret = RedirectSignInTransactions.CreateBrowserSecret();

        var taken = await Transactions.TakeAsync(TenantId, state, secret, CancellationToken.None);

        Assert.Null(taken);
    }

    #endregion

    #region StoreAsync Tests

    [Fact]
    public async Task StoreAsync_WhenTheStateExists_Throws()
    {
        var state = RedirectSignInTransactions.CreateState();
        var secret = RedirectSignInTransactions.CreateBrowserSecret();
        var expiresWhen = Time.GetUtcNow().AddMinutes(15);
        await Transactions.StoreAsync(
            TenantId,
            state,
            secret,
            CreateTransaction(),
            expiresWhen,
            CancellationToken.None
        );

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Transactions.StoreAsync(
                TenantId,
                state,
                secret,
                CreateTransaction(),
                expiresWhen,
                CancellationToken.None
            )
        );
    }

    #endregion

    #region CreateState Tests

    [Fact]
    public void CreateState_WhenCalled_Returns43Base64UrlCharacters()
    {
        var state = RedirectSignInTransactions.CreateState();

        Assert.Equal(43, state.Length);
        Assert.All(state, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
    }

    #endregion

    /// <summary>
    /// Composes the in-process coordination provider for a single node.
    /// </summary>
    private static class SingleNodeCoordination
    {
        private const string Cluster = "test";

        public static ServiceProvider CreateServiceProvider(TimeProvider timeProvider)
        {
            var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);

            var serviceCollection = new ServiceCollection();
            serviceCollection.AddSingleton(timeProvider);
            serviceCollection.AddLogging();
            serviceCollection.AddMetrics();
            serviceCollection.AddCoordination(builder =>
                builder.AddInProcessProvider().UseSingleNode().Bind(binding)
            );

            return serviceCollection.BuildServiceProvider(
                new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
            );
        }

        public static IOptions<CoordinationHostOptions> CreateHostOptions() =>
            Options.Create(new CoordinationHostOptions { Cluster = Cluster });
    }
}
