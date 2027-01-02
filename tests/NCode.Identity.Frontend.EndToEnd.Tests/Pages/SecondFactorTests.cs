// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using Microsoft.Playwright;
using NCode.Identity.EndToEnd.TestSupport;
using NCode.Identity.Frontend.EndToEnd.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.Frontend.EndToEnd.Tests.Pages;

[Collection(FrontendCollection.Name)]
public sealed class SecondFactorTests(FrontendEnvironment environment)
{
    #region Helpers

    private static async ValueTask SignInWithPasswordAsync(
        IPage page,
        string origin,
        string userName,
        string password,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await page.GotoAsync($"{origin}/account/login?ReturnUrl=%2Faccount%2F");
        await page.Locator("#username").FillAsync(userName);
        await page.Locator("#password").FillAsync(password);
        await page.Locator("#login").ClickAsync();
    }

    private static async ValueTask SignOutAsync(
        IPage page,
        string origin,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await page.GotoAsync($"{origin}/account/");
        await page.Locator("#logout").ClickAsync();

        var confirm = page.Locator("#logout-confirm");
        var loginForm = page.Locator("#username");
        await confirm.Or(loginForm).First.WaitForAsync();
        if (await confirm.IsVisibleAsync())
            await confirm.ClickAsync();

        await loginForm.WaitForAsync();
    }

    private static async ValueTask AssertSignedInAsync(
        IPage page,
        string origin,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await page.GotoAsync($"{origin}/account/");
        await Assertions.Expect(page.Locator("#logout")).ToBeVisibleAsync();
    }

    private static async ValueTask ConfirmPasswordAsync(
        IPage page,
        string password,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // A password that was just typed to sign in may already count, so the page asks for it only when it must.
        var confirm = page.Locator("#confirm-password");
        var enroll = page.Locator("#enroll");
        await confirm.Or(enroll).First.WaitForAsync();
        if (!await confirm.IsVisibleAsync())
            return;

        await page.Locator("#password").FillAsync(password);
        await confirm.ClickAsync();
    }

    private static async ValueTask<string> ReadSetupKeyAsync(
        IPage page,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var setupKey = page.Locator("#setup-key");
        await setupKey.WaitForAsync();
        return (await setupKey.InnerTextAsync()).Trim();
    }

    // A code of the next 30-second step is within the drift the host accepts and is never the code the enrollment
    // consumed.
    private static string ComputeFreshCode(string setupKey) =>
        TotpCodes.Compute(setupKey, DateTimeOffset.UtcNow.AddSeconds(30));

    #endregion

    #region Tests

    [Fact]
    public async Task TotpAuthenticator_EnrolledFromTheSecurityPage_SignsInAsTheSecondFactor()
    {
        var host = environment.OpenIdHost;
        var origin = host.Origin;
        var (userName, password) = await EndToEndAccounts.CreateAsync(host, CancellationToken.None);
        await using var context = await environment.NewContextAsync(
            BrowserType.Chromium,
            CancellationToken.None
        );
        var page = await context.NewPageAsync();

        await SignInWithPasswordAsync(page, origin, userName, password, CancellationToken.None);
        await AssertSignedInAsync(page, origin, CancellationToken.None);

        await page.GotoAsync($"{origin}/account/security");
        await page.GetByRole(AriaRole.Button, new() { Name = "Authenticator app" }).ClickAsync();
        await ConfirmPasswordAsync(page, password, CancellationToken.None);

        var setupKey = await ReadSetupKeyAsync(page, CancellationToken.None);
        await page.Locator("#code").FillAsync(TotpCodes.Compute(setupKey, DateTimeOffset.UtcNow));
        await page.Locator("#enroll").ClickAsync();
        await page.Locator("#second-factors").WaitForAsync();

        await SignOutAsync(page, origin, CancellationToken.None);
        await SignInWithPasswordAsync(page, origin, userName, password, CancellationToken.None);
        await page.Locator("#code").FillAsync(ComputeFreshCode(setupKey));
        await page.Locator("#verify").ClickAsync();

        await AssertSignedInAsync(page, origin, CancellationToken.None);
    }

    [Fact]
    public async Task Passkey_EnrolledFromTheSecurityPage_SignsInAsTheSecondFactor()
    {
        var host = environment.OpenIdHost;
        var origin = host.Origin;
        var (userName, password) = await EndToEndAccounts.CreateAsync(host, CancellationToken.None);
        await using var context = await environment.NewContextAsync(
            BrowserType.Chromium,
            CancellationToken.None
        );
        var page = await context.NewPageAsync();

        var session = await context.NewCDPSessionAsync(page);
        await session.SendAsync("WebAuthn.enable");
        await session.SendAsync(
            "WebAuthn.addVirtualAuthenticator",
            new Dictionary<string, object>
            {
                ["options"] = new Dictionary<string, object>
                {
                    ["protocol"] = "ctap2",
                    ["transport"] = "internal",
                    ["hasResidentKey"] = true,
                    ["hasUserVerification"] = true,
                    ["isUserVerified"] = true,
                    ["automaticPresenceSimulation"] = true,
                },
            }
        );

        await SignInWithPasswordAsync(page, origin, userName, password, CancellationToken.None);
        await AssertSignedInAsync(page, origin, CancellationToken.None);

        await page.GotoAsync($"{origin}/account/security");
        await page.GetByRole(AriaRole.Button, new() { Name = "Passkey" }).ClickAsync();
        await ConfirmPasswordAsync(page, password, CancellationToken.None);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create a passkey" }).ClickAsync();
        await page.Locator("#second-factors").WaitForAsync();

        await SignOutAsync(page, origin, CancellationToken.None);
        await SignInWithPasswordAsync(page, origin, userName, password, CancellationToken.None);
        await page.GetByRole(AriaRole.Button, new() { Name = "Use my passkey" }).ClickAsync();
        await page.Locator("#logout").WaitForAsync();

        await AssertSignedInAsync(page, origin, CancellationToken.None);
    }

    [Fact]
    public async Task SignIn_RequiredFactorAndNone_EnrollsOneAndSignsIn()
    {
        var host = environment.OpenIdHost;
        var origin = host.Origin;
        var (userName, password) = await EndToEndAccounts.CreateAsync(host, CancellationToken.None);
        await using var context = await environment.NewContextAsync(
            BrowserType.Chromium,
            CancellationToken.None
        );
        var page = await context.NewPageAsync();

        try
        {
            await EndToEndAccounts.RequireSecondFactorAsync(
                host,
                isRequired: true,
                CancellationToken.None
            );

            await SignInWithPasswordAsync(page, origin, userName, password, CancellationToken.None);
            await page.WaitForURLAsync(new Regex("/account/login/enroll"));

            await page.GetByRole(AriaRole.Button, new() { Name = "Authenticator app" })
                .ClickAsync();
            var setupKey = await ReadSetupKeyAsync(page, CancellationToken.None);
            await page.Locator("#code")
                .FillAsync(TotpCodes.Compute(setupKey, DateTimeOffset.UtcNow));
            await page.Locator("#enroll").ClickAsync();

            await AssertSignedInAsync(page, origin, CancellationToken.None);
        }
        finally
        {
            await EndToEndAccounts.RequireSecondFactorAsync(
                host,
                isRequired: false,
                CancellationToken.None
            );
        }
    }

    #endregion
}
