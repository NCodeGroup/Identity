// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using NCode.Buffers;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Connections;

// A tenant signs its users in through an oidc connection to another tenant of the host: the browser goes to the
// upstream's authorization endpoint, returns to the connection's callback, and the downstream issues its own tokens
// for a subject resolved from the connection and the upstream's subject (ADR-1562, ADR-1563).
public class OpenIdConnectSignInTests
{
    private const string UpstreamTenantId = "upstream";
    private const string DownstreamTenantId = "downstream";
    private const string UpstreamIssuer = "https://upstream.auth.test";
    private const string DownstreamOrigin = "https://downstream.auth.test";
    private const string ConnectionName = "partner";
    private const string UserName = "alice";
    private const string Password = "Correct-Horse-9!";
    private const string PublicRedirectUri = "https://client.example/callback";
    private const string LoginPath = "/account/login";
    private const string StartPath = "/account/connections/partner/start";
    private const string CallbackPath = "/account/connections/partner/callback";
    private const string RedirectSignInCookieName =
        "__Host-NCode.Identity.Interactive.RedirectSignIn";

    #region Scaffolding

    private sealed record Arrangement(
        HttpClient Upstream,
        HttpClient Downstream,
        string PublicClientId
    );

    private static HttpClient CreateClient(HostApplicationFactory factory, string origin) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri(origin),
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

    private static async ValueTask<JsonElement> PostAsync(
        HttpClient administrator,
        string path,
        object body,
        CancellationToken cancellationToken
    )
    {
        using var response = await administrator.PostAsJsonAsync(path, body, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"POST {path}: {text}");
        return JsonElement.Parse(text);
    }

    private static string ReadString(JsonElement element, string name)
    {
        var value = element.GetProperty(name).GetString();
        Assert.NotNull(value);
        return value;
    }

    private static async ValueTask CreateTenantAsync(
        HttpClient administrator,
        string tenantId,
        CancellationToken cancellationToken
    ) =>
        await PostAsync(
            administrator,
            $"/api/teams/{HostApplicationFactory.TeamId}/tenants",
            new
            {
                tenantId,
                displayName = tenantId,
                isDisabled = false,
                settings = new { },
            },
            cancellationToken
        );

    private static async ValueTask<string> GetLocalConnectionIdAsync(
        HttpClient administrator,
        string tenantId,
        CancellationToken cancellationToken
    )
    {
        var text = await administrator.GetStringAsync(
            $"/api/tenants/{tenantId}/connections",
            cancellationToken
        );
        return JsonElement
            .Parse(text)
            .GetProperty("items")
            .EnumerateArray()
            .Where(item => item.GetProperty("name").GetString() == "local")
            .Select(item => ReadString(item, "connectionId"))
            .Single();
    }

    // Creates the tenants, the upstream's user and confidential client, and the downstream's connection, its secret
    // and a public client allowed the connection.
    private static async ValueTask<Arrangement> ArrangeAsync(
        FederatedTenantsApplicationFactory factory,
        string connectionIssuer,
        CancellationToken cancellationToken
    )
    {
        using var administrator = await factory.CreateAdministratorClientAsync(cancellationToken);
        await CreateTenantAsync(administrator, UpstreamTenantId, cancellationToken);
        await CreateTenantAsync(administrator, DownstreamTenantId, cancellationToken);

        var localConnectionId = await GetLocalConnectionIdAsync(
            administrator,
            UpstreamTenantId,
            cancellationToken
        );
        await PostAsync(
            administrator,
            $"/api/tenants/{UpstreamTenantId}/connections/{localConnectionId}/local-accounts",
            new { userName = UserName, password = Password },
            cancellationToken
        );

        var callbackUri = $"{DownstreamOrigin}{CallbackPath}";
        var upstreamClient = await PostAsync(
            administrator,
            $"/api/tenants/{UpstreamTenantId}/clients",
            new
            {
                isDisabled = false,
                settings = new Dictionary<string, object>
                {
                    ["redirect_uris"] = new[] { callbackUri },
                    ["token_endpoint_auth_method"] = OpenIdProtocol
                        .ClientAuthenticationMethods
                        .ClientSecretBasic,
                },
            },
            cancellationToken
        );
        var upstreamClientId = ReadString(upstreamClient, "clientId");
        var upstreamSecret = await PostAsync(
            administrator,
            $"/api/tenants/{UpstreamTenantId}/clients/{upstreamClientId}/secrets",
            new
            {
                secretType = "symmetric",
                keySizeBits = 256,
                expiresWhen = DateTimeOffset.UtcNow.AddYears(1),
            },
            cancellationToken
        );
        var secretMaterial = ReadString(upstreamSecret, "secretMaterial");

        var connection = await PostAsync(
            administrator,
            $"/api/tenants/{DownstreamTenantId}/connections",
            new
            {
                name = ConnectionName,
                displayName = "Partner",
                strategy = "oidc",
                options = new
                {
                    issuer = connectionIssuer,
                    client_id = upstreamClientId,
                    client_authentication_method = OpenIdProtocol
                        .ClientAuthenticationMethods
                        .ClientSecretBasic,
                },
            },
            cancellationToken
        );
        var connectionId = ReadString(connection, "connectionId");
        await PostAsync(
            administrator,
            $"/api/tenants/{DownstreamTenantId}/connections/{connectionId}/secrets/shared",
            new { value = secretMaterial, expiresWhen = DateTimeOffset.UtcNow.AddYears(1) },
            cancellationToken
        );

        var publicClient = await PostAsync(
            administrator,
            $"/api/tenants/{DownstreamTenantId}/clients",
            new
            {
                isDisabled = false,
                settings = new Dictionary<string, object>
                {
                    ["redirect_uris"] = new[] { PublicRedirectUri },
                    ["token_endpoint_auth_method"] = OpenIdProtocol
                        .ClientAuthenticationMethods
                        .None,
                    ["allowed_connections"] = new[] { "local", ConnectionName },
                },
            },
            cancellationToken
        );
        var publicClientId = ReadString(publicClient, "clientId");

        var upstream = CreateClient(factory, UpstreamIssuer);
        var downstream = CreateClient(factory, DownstreamOrigin);
        return new Arrangement(upstream, downstream, publicClientId);
    }

    private static Uri ReadLocation(HttpResponseMessage response, Uri baseUri)
    {
        Assert.True(
            response.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther,
            $"Expected a redirect, got {response.StatusCode}."
        );
        Assert.NotNull(response.Headers.Location);
        return new Uri(baseUri, response.Headers.Location.OriginalString);
    }

    private static string? ReadCookie(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            return null;

        foreach (var setCookie in setCookies)
        {
            var pair = setCookie.Split(';')[0];
            var separator = pair.IndexOf('=');
            if (separator <= 0)
                continue;

            var value = pair[(separator + 1)..];
            if (
                string.Equals(pair[..separator], name, StringComparison.Ordinal)
                && value.Length > 0
            )
                return value;
        }

        return null;
    }

    // Parks the public client's authorization request at the downstream and returns the URL the login page returns to.
    private static async ValueTask<string> ParkAuthorizationRequestAsync(
        Arrangement arrangement,
        CancellationToken cancellationToken
    )
    {
        var query =
            $"?client_id={Uri.EscapeDataString(arrangement.PublicClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(PublicRedirectUri)}"
            + "&response_type=code&scope=openid&state=abc123"
            + TestPkce.QueryParameters;
        using var response = await arrangement.Downstream.GetAsync(
            "/oauth2/authorize" + query,
            cancellationToken
        );
        var downstreamBase = new Uri(DownstreamOrigin);
        var location = ReadLocation(response, downstreamBase);
        Assert.Equal(LoginPath, location.AbsolutePath);
        var returnUrl = HttpUtility.ParseQueryString(location.Query)["ReturnUrl"];
        Assert.NotNull(returnUrl);
        Assert.NotEmpty(returnUrl);
        return returnUrl;
    }

    private static async ValueTask<HttpResponseMessage> PostStartAsync(
        HttpClient downstream,
        string returnUrl,
        CancellationToken cancellationToken
    ) =>
        await InteractiveLogin.PostFormAsync(
            downstream,
            $"{LoginPath}?ReturnUrl={Uri.EscapeDataString(returnUrl)}",
            StartPath,
            sessionCookie: null,
            new Dictionary<string, string> { ["ReturnUrl"] = returnUrl },
            cancellationToken
        );

    private static async ValueTask<HttpResponseMessage> GetWithCookieAsync(
        HttpClient client,
        string pathAndQuery,
        string cookieName,
        string cookieValue,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
        request.Headers.Add("Cookie", $"{cookieName}={cookieValue}");
        return await client.SendAsync(request, cancellationToken);
    }

    // Runs the whole sign-in through the partner connection and returns the subject of the downstream's ID token.
    private static async ValueTask<string> SignInAsync(
        Arrangement arrangement,
        CancellationToken cancellationToken
    )
    {
        var downstreamBase = new Uri(DownstreamOrigin);
        var returnUrl = await ParkAuthorizationRequestAsync(arrangement, cancellationToken);

        using var start = await PostStartAsync(
            arrangement.Downstream,
            returnUrl,
            cancellationToken
        );
        var authorizeUrl = ReadLocation(start, downstreamBase);
        Assert.Equal(UpstreamIssuer, authorizeUrl.GetLeftPart(UriPartial.Authority));
        var browserSecret = ReadCookie(start, RedirectSignInCookieName);
        Assert.NotNull(browserSecret);

        var upstreamSession = await InteractiveLogin.SignInAsync(
            arrangement.Upstream,
            UserName,
            Password,
            cancellationToken
        );
        using var authorize = await GetWithCookieAsync(
            arrangement.Upstream,
            authorizeUrl.PathAndQuery,
            InteractiveLogin.SessionCookieName,
            upstreamSession,
            cancellationToken
        );
        var callbackUrl = ReadLocation(authorize, authorizeUrl);
        Assert.Equal(DownstreamOrigin, callbackUrl.GetLeftPart(UriPartial.Authority));
        Assert.Equal(CallbackPath, callbackUrl.AbsolutePath);

        using var callback = await GetWithCookieAsync(
            arrangement.Downstream,
            callbackUrl.PathAndQuery,
            RedirectSignInCookieName,
            browserSecret,
            cancellationToken
        );
        var continueUrl = ReadLocation(callback, downstreamBase);
        var expectedUrl = new Uri(downstreamBase, returnUrl);
        Assert.Equal(expectedUrl.PathAndQuery, continueUrl.PathAndQuery);
        var downstreamSession = ReadCookie(callback, InteractiveLogin.SessionCookieName);
        Assert.NotNull(downstreamSession);

        using var resumed = await GetWithCookieAsync(
            arrangement.Downstream,
            continueUrl.PathAndQuery,
            InteractiveLogin.SessionCookieName,
            downstreamSession,
            cancellationToken
        );
        var clientRedirect = ReadLocation(resumed, downstreamBase);
        Assert.Equal(PublicRedirectUri, clientRedirect.GetLeftPart(UriPartial.Path));
        var code = HttpUtility.ParseQueryString(clientRedirect.Query)["code"];
        Assert.NotNull(code);

        return await RedeemAsync(arrangement, code, cancellationToken);
    }

    private static async ValueTask<string> RedeemAsync(
        Arrangement arrangement,
        string code,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/oauth2/token");
        request.Content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = PublicRedirectUri,
                ["client_id"] = arrangement.PublicClientId,
                ["code_verifier"] = TestPkce.CodeVerifier,
            }
        );
        using var response = await arrangement.Downstream.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);

        var idToken = JsonElement.Parse(text).GetProperty("id_token").GetString();
        Assert.NotNull(idToken);
        var payloadSegment = idToken.Split('.')[1];
        var payloadBytes = BinaryTextEncoding.DecodeToArray(
            payloadSegment,
            BinaryTextFormat.Base64UrlStrict
        );
        var payload = JsonElement.Parse(SecureEncoding.UTF8.GetString(payloadBytes));
        return ReadString(payload, "sub");
    }

    #endregion

    #region SignIn Tests

    [Fact]
    public async Task SignIn_WhenTheUpstreamTenantAuthenticatesTheUser_IssuesTokens()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, UpstreamIssuer, CancellationToken.None);

        var first = await SignInAsync(arrangement, CancellationToken.None);
        var second = await SignInAsync(arrangement, CancellationToken.None);

        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task SignIn_WhenTheUpstreamIssuerDiffers_ReturnsToTheLoginPageWithConnectionFailed()
    {
        await using var factory = new FederatedTenantsApplicationFactory();
        var arrangement = await ArrangeAsync(factory, UpstreamIssuer + "/", CancellationToken.None);
        var returnUrl = await ParkAuthorizationRequestAsync(arrangement, CancellationToken.None);

        using var start = await PostStartAsync(
            arrangement.Downstream,
            returnUrl,
            CancellationToken.None
        );

        var location = ReadLocation(start, new Uri(DownstreamOrigin));
        Assert.Equal(LoginPath, location.AbsolutePath);
        Assert.Equal("connection_failed", HttpUtility.ParseQueryString(location.Query)["error"]);
    }

    #endregion
}
