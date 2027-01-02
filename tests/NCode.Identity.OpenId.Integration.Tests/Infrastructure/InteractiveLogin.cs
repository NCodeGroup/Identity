// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web;
using NCode.Buffers;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// Signs an end-user in through the interactive login page and returns the OP session cookie, so a test can drive the
/// authorization endpoint as an authenticated user agent.
/// </summary>
public static partial class InteractiveLogin
{
    /// <summary>
    /// The name of the OP session cookie the interactive login issues.
    /// </summary>
    public const string SessionCookieName = "__Host-NCode.Identity.Interactive";

    private const string LoginPath = "/account/login";
    private const string ReturnUrl = "/foo";
    private const string AntiforgeryRequestCookieName = "__Host-XSRF-TOKEN";
    private const string AntiforgeryFieldName = "__RequestVerificationToken";
    private const string AntiforgeryCookiePrefix = "__Host-NCode.Identity.Antiforgery";
    private const string EnrollPath = "/account/login/enroll";
    private const string EnrollSetupPath = "/account/login/enroll/setup";

    /// <summary>
    /// The name of the cookie that holds a sign-in whose password is verified while it completes or enrolls a second
    /// factor.
    /// </summary>
    public const string PendingSignInCookieName = "__Host-NCode.Identity.Interactive.PendingSignIn";

    /// <summary>
    /// The path of the interactive surface's logout confirmation page, which an end-session request that needs the
    /// end-user's confirmation redirects to.
    /// </summary>
    public const string LogoutConfirmPath = "/account/logout/confirm";

    /// <summary>
    /// Signs <paramref name="userName"/> in and returns the value of the session cookie. The client must not handle
    /// cookies itself, so the test sends the cookie explicitly.
    /// </summary>
    /// <param name="client">The <see cref="HttpClient"/> of the host, with automatic redirects and cookies off.</param>
    /// <param name="userName">The user name of a seeded local account.</param>
    /// <param name="password">The password of the account.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The value of the <see cref="SessionCookieName"/> cookie.</returns>
    public static async ValueTask<string> SignInAsync(
        HttpClient client,
        string userName,
        string password,
        CancellationToken cancellationToken
    )
    {
        using var login = await SubmitLoginAsync(
            client,
            userName,
            password,
            ReturnUrl,
            cancellationToken
        );
        Assert.Equal(HttpStatusCode.Found, login.StatusCode);

        var sessionCookie = ReadSessionCookie(login);
        Assert.NotNull(sessionCookie);
        return sessionCookie;
    }

    /// <summary>
    /// Signs <paramref name="userName"/> in as <see cref="SignInAsync"/> does and, when the login sends the account to
    /// the enrollment because its tenant requires a second factor it doesn't hold, enrolls an authenticator app during
    /// the sign-in, as the first sign-in of setup's administrator does, with a code of the system clock. The client
    /// must not handle cookies itself.
    /// </summary>
    /// <param name="client">The <see cref="HttpClient"/> of the host, with automatic redirects and cookies off.</param>
    /// <param name="userName">The user name of a local account.</param>
    /// <param name="password">The password of the account.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The value of the <see cref="SessionCookieName"/> cookie.</returns>
    public static async ValueTask<string> SignInEnrollingAsync(
        HttpClient client,
        string userName,
        string password,
        CancellationToken cancellationToken
    )
    {
        using var login = await SubmitLoginAsync(
            client,
            userName,
            password,
            ReturnUrl,
            cancellationToken
        );
        Assert.Equal(HttpStatusCode.Found, login.StatusCode);
        var location = ReadLocation(login);
        if (location.AbsolutePath != EnrollPath)
        {
            var sessionCookie = ReadSessionCookie(login);
            Assert.NotNull(sessionCookie);
            return sessionCookie;
        }

        var pendingCookie = ReadSetCookieValue(login, PendingSignInCookieName);
        Assert.NotNull(pendingCookie);
        var pendingHeaders = new Dictionary<string, string>
        {
            ["Cookie"] = $"{PendingSignInCookieName}={pendingCookie}",
        };
        using var chosen = await PostFormAsync(
            client,
            EnrollPath,
            EnrollPath,
            sessionCookie: null,
            new Dictionary<string, string> { ["kind"] = "totp" },
            pendingHeaders,
            cancellationToken
        );
        var setupLocation = ReadLocation(chosen);
        Assert.Equal(EnrollSetupPath, setupLocation.AbsolutePath);
        var flow = HttpUtility.ParseQueryString(setupLocation.Query)["flow"];
        Assert.NotNull(flow);

        using var setupRequest = new HttpRequestMessage(HttpMethod.Get, setupLocation.PathAndQuery);
        setupRequest.Headers.Add("Cookie", pendingHeaders["Cookie"]);
        using var setupPage = await client.SendAsync(setupRequest, cancellationToken);
        var page = await setupPage.Content.ReadAsStringAsync(cancellationToken);
        var match = SetupKeyRegex().Match(page);
        Assert.True(match.Success, page);
        var code = ComputeTotpCode(match.Groups[1].Value, TimeProvider.System.GetUtcNow());

        using var enrolled = await PostFormAsync(
            client,
            setupLocation.PathAndQuery,
            EnrollSetupPath,
            sessionCookie: null,
            new Dictionary<string, string>
            {
                ["kind"] = "totp",
                ["flow"] = flow,
                ["code"] = code,
                ["name"] = "Authenticator app",
            },
            pendingHeaders,
            cancellationToken
        );
        var enrolledCookie = ReadSessionCookie(enrolled);
        Assert.True(
            enrolledCookie is not null,
            $"{(int)enrolled.StatusCode} {enrolled.Headers.Location}"
        );
        return enrolledCookie;
    }

    /// <summary>
    /// Posts the interactive login form for <paramref name="userName"/> and returns the response, whatever its status,
    /// so a test can assert a refusal as well as a sign-in. The caller disposes the response.
    /// </summary>
    /// <param name="client">The <see cref="HttpClient"/> of the host, with automatic redirects and cookies off.</param>
    /// <param name="userName">The user name of a local account.</param>
    /// <param name="password">The password sent for the account.</param>
    /// <param name="returnUrl">The local URL the login page was asked to return to.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response of the login form post.</returns>
    public static ValueTask<HttpResponseMessage> SubmitLoginAsync(
        HttpClient client,
        string userName,
        string password,
        string returnUrl,
        CancellationToken cancellationToken
    ) =>
        PostFormAsync(
            client,
            $"{LoginPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}",
            LoginPath,
            sessionCookie: null,
            new Dictionary<string, string>
            {
                ["username"] = userName,
                ["password"] = password,
                ["ReturnUrl"] = returnUrl,
            },
            cancellationToken
        );

    /// <summary>
    /// Reads the value of the session cookie that a response sets.
    /// </summary>
    /// <param name="response">The response of a sign-in or a form post.</param>
    /// <returns>The value of the <see cref="SessionCookieName"/> cookie, or <see langword="null"/> when the response
    /// does not set it.</returns>
    public static string? ReadSessionCookie(HttpResponseMessage response) =>
        ReadSetCookieValue(response, SessionCookieName);

    /// <summary>
    /// Posts a form of the interactive surface the way a browser does: it loads the page to obtain the antiforgery
    /// cookies (a page the host serves no bundle for answers <c>503</c> but still sets them), then posts the fields
    /// with the antiforgery token. The caller disposes the response.
    /// </summary>
    /// <param name="client">The <see cref="HttpClient"/> of the host, with automatic redirects and cookies off.</param>
    /// <param name="pageUrl">The URL of the page that renders the form.</param>
    /// <param name="actionPath">The path the form posts to.</param>
    /// <param name="sessionCookie">The value of the session cookie to send, or <see langword="null"/> to send
    /// none.</param>
    /// <param name="fields">The form fields, without the antiforgery token.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response of the form post.</returns>
    public static ValueTask<HttpResponseMessage> PostFormAsync(
        HttpClient client,
        string pageUrl,
        string actionPath,
        string? sessionCookie,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken
    ) =>
        PostFormAsync(
            client,
            pageUrl,
            actionPath,
            sessionCookie,
            fields,
            FrozenDictionary<string, string>.Empty,
            cancellationToken
        );

    /// <summary>
    /// Posts a form of the interactive surface the way a browser does, as the overload without headers does, and sends
    /// <paramref name="headers"/> with both the page load and the post, such as the remote address a test host reads or
    /// the <c>Sec-Fetch-Mode</c> a browser sends. The caller disposes the response.
    /// </summary>
    /// <param name="client">The <see cref="HttpClient"/> of the host, with automatic redirects and cookies off.</param>
    /// <param name="pageUrl">The URL of the page that renders the form.</param>
    /// <param name="actionPath">The path the form posts to.</param>
    /// <param name="sessionCookie">The value of the session cookie to send, or <see langword="null"/> to send
    /// none.</param>
    /// <param name="fields">The form fields, without the antiforgery token.</param>
    /// <param name="headers">The request headers both requests carry, besides the cookies.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response of the form post.</returns>
    public static async ValueTask<HttpResponseMessage> PostFormAsync(
        HttpClient client,
        string pageUrl,
        string actionPath,
        string? sessionCookie,
        IReadOnlyDictionary<string, string> fields,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken
    )
    {
        using var pageRequest = new HttpRequestMessage(HttpMethod.Get, pageUrl);
        AddHeaders(pageRequest, headers);
        if (sessionCookie is not null)
            pageRequest.Headers.Add("Cookie", $"{SessionCookieName}={sessionCookie}");

        using var page = await client.SendAsync(pageRequest, cancellationToken);
        var requestToken = ReadSetCookieValue(page, AntiforgeryRequestCookieName);
        var cookieToken = ReadSetCookieRaw(page, AntiforgeryCookiePrefix);

        using var request = new HttpRequestMessage(HttpMethod.Post, actionPath);
        AddHeaders(request, headers);
        List<string> cookies = [];
        if (sessionCookie is not null)
            cookies.Add($"{SessionCookieName}={sessionCookie}");
        if (cookieToken is not null)
            cookies.Add(cookieToken);
        if (requestToken is not null)
            cookies.Add($"{AntiforgeryRequestCookieName}={Uri.EscapeDataString(requestToken)}");
        if (cookies.Count > 0)
            request.Headers.Add("Cookie", string.Join("; ", cookies));

        var form = fields.ToDictionary(field => field.Key, field => field.Value);
        form[AntiforgeryFieldName] = requestToken ?? string.Empty;
        request.Content = new FormUrlEncodedContent(form);

        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Sends an end-session request that needs the end-user's confirmation and answers the confirmation page the way a
    /// browser does: it asserts the request redirects to the logout confirmation page carrying the one-time continue
    /// URL, then posts the answer to it. The caller disposes the response.
    /// </summary>
    /// <param name="client">The <see cref="HttpClient"/> of the host, with automatic redirects and cookies off.</param>
    /// <param name="endSessionUrl">The URL of the end-session request, with its query.</param>
    /// <param name="sessionCookie">The value of the session cookie to send.</param>
    /// <param name="action">The <c>action</c> the form posts, <c>logout</c> to confirm or <c>cancel</c> to
    /// decline.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response of the confirmation form post.</returns>
    public static async ValueTask<HttpResponseMessage> AnswerEndSessionConfirmationAsync(
        HttpClient client,
        string endSessionUrl,
        string sessionCookie,
        string action,
        CancellationToken cancellationToken
    )
    {
        using var challenge = await GetWithSessionAsync(
            client,
            endSessionUrl,
            sessionCookie,
            cancellationToken
        );
        Assert.Equal(HttpStatusCode.Found, challenge.StatusCode);
        Assert.NotNull(challenge.Headers.Location);

        var location = new Uri(
            new Uri("http://localhost"),
            challenge.Headers.Location.OriginalString
        );
        Assert.Equal(LogoutConfirmPath, location.AbsolutePath);

        var returnUrl = HttpUtility.ParseQueryString(location.Query)["ReturnUrl"];
        Assert.NotNull(returnUrl);
        Assert.NotEmpty(returnUrl);

        return await PostFormAsync(
            client,
            location.PathAndQuery,
            LogoutConfirmPath,
            sessionCookie,
            new Dictionary<string, string> { ["action"] = action, ["ReturnUrl"] = returnUrl },
            cancellationToken
        );
    }

    /// <summary>
    /// Sends an end-session request that needs the end-user's confirmation, confirms it on the confirmation page, and
    /// follows the redirect to the one-time continue URL that resumes the logout. The caller disposes the response.
    /// </summary>
    /// <param name="client">The <see cref="HttpClient"/> of the host, with automatic redirects and cookies off.</param>
    /// <param name="endSessionUrl">The URL of the end-session request, with its query.</param>
    /// <param name="sessionCookie">The value of the session cookie to send.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response of the resumed logout.</returns>
    public static async ValueTask<HttpResponseMessage> ConfirmEndSessionAsync(
        HttpClient client,
        string endSessionUrl,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        using var confirmation = await AnswerEndSessionConfirmationAsync(
            client,
            endSessionUrl,
            sessionCookie,
            "logout",
            cancellationToken
        );
        Assert.Equal(HttpStatusCode.Found, confirmation.StatusCode);
        Assert.NotNull(confirmation.Headers.Location);

        var continueUrl = new Uri(
            new Uri("http://localhost"),
            confirmation.Headers.Location.OriginalString
        );
        return await GetWithSessionAsync(
            client,
            continueUrl.PathAndQuery,
            sessionCookie,
            cancellationToken
        );
    }

    private static void AddHeaders(
        HttpRequestMessage request,
        IReadOnlyDictionary<string, string> headers
    )
    {
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);
    }

    private static async ValueTask<HttpResponseMessage> GetWithSessionAsync(
        HttpClient client,
        string url,
        string sessionCookie,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", $"{SessionCookieName}={sessionCookie}");
        return await client.SendAsync(request, cancellationToken);
    }

    // Reads the location a response redirects to, against a base for a relative one.
    private static Uri ReadLocation(HttpResponseMessage response)
    {
        var location = response.Headers.Location;
        Assert.NotNull(location);
        return location.IsAbsoluteUri ? location : new Uri(new Uri("http://localhost"), location);
    }

    // Computes the code of RFC 6238 from the key the setup page shows, as an authenticator app does.
    [SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "RFC 6238 computes a code with HMAC-SHA-1, which every authenticator app supports."
    )]
    private static string ComputeTotpCode(string setupKey, DateTimeOffset now)
    {
        var base32 = setupKey.Replace(" ", string.Empty, StringComparison.Ordinal);
        var secret = BinaryTextEncoding.DecodeToArray(base32, BinaryTextFormat.Base32);
        var counter = BitConverter.GetBytes(now.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(counter);

        var hash = HMACSHA1.HashData(secret, counter);
        var offset = hash[^1] & 0x0F;
        var number =
            (hash[offset] & 0x7F) << 24
            | hash[offset + 1] << 16
            | hash[offset + 2] << 8
            | hash[offset + 3];
        return (number % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("<code id=\"setup-key\">([A-Z2-7 ]+)</code>")]
    private static partial Regex SetupKeyRegex();

    // Reads the value of the cookie of exactly this name, so the session cookie is never confused with the pending
    // sign-in cookie, whose name starts with it.
    private static string? ReadSetCookieValue(HttpResponseMessage response, string name)
    {
        var raw = ReadSetCookieRaw(response, name + "=");
        if (raw is null)
            return null;

        var value = raw[(raw.IndexOf('=') + 1)..];
        return Uri.UnescapeDataString(value);
    }

    private static string? ReadSetCookieRaw(HttpResponseMessage response, string namePrefix)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies))
            return null;

        return cookies
            .Select(cookie => cookie.Split(';')[0])
            .FirstOrDefault(firstPart =>
                firstPart.StartsWith(namePrefix, StringComparison.Ordinal)
            );
    }
}
