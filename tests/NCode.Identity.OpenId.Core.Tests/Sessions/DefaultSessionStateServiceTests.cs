// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Moq;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Contexts;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Sessions;

public class DefaultSessionStateServiceTests : BaseTests
{
    private const string ClientId = "client-1";
    private const string Digest = "digest-value";
    private const string Salt = "salt-value";

    private Mock<ICryptoService> MockCryptoService { get; }
    private DefaultSessionStateService Service { get; }

    public DefaultSessionStateServiceTests()
    {
        MockCryptoService = CreateStrictMock<ICryptoService>();
        Service = new DefaultSessionStateService(MockCryptoService.Object);
    }

    #region Scaffolding

    private Mock<OpenIdContext> CreateContext(DefaultHttpContext httpContext)
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.SetupGet(x => x.Http).Returns(httpContext).Verifiable();
        return mockContext;
    }

    private void SetupSalt() =>
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns(Salt)
            .Verifiable();

    private void SetupDigest(string expectedInput) =>
        MockCryptoService
            .Setup(x =>
                x.HashValue(
                    expectedInput,
                    HashAlgorithmName.SHA256,
                    BinaryTextFormat.Base64UrlStrict,
                    null
                )
            )
            .Returns(Digest)
            .Verifiable();

    #endregion

    [Fact]
    public void CreateSessionState_WhenNoBrowserStateCookie_SetsCookieAndReturnsState()
    {
        var httpContext = new DefaultHttpContext();
        var mockContext = CreateContext(httpContext);

        const string browserState = "browser-state";
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(browserState)
            .Verifiable();
        SetupSalt();
        SetupDigest($"{ClientId} https://rp.example {browserState} {Salt}");

        var result = Service.CreateSessionState(
            mockContext.Object,
            ClientId,
            new Uri("https://rp.example/callback")
        );

        Assert.Equal($"{Digest}.{Salt}", result);

        var setCookie = httpContext.Response.Headers.SetCookie.ToString();
        Assert.Contains(
            $"{DefaultSessionStateService.BrowserStateCookieName}={browserState}",
            setCookie
        );
        Assert.Contains("samesite=none", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreateSessionState_WhenNoBrowserState_WritesAHostOnlyCookie()
    {
        var httpContext = new DefaultHttpContext();
        var mockContext = CreateContext(httpContext);

        const string browserState = "browser-state";
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(browserState)
            .Verifiable();
        SetupSalt();
        SetupDigest($"{ClientId} https://rp.example {browserState} {Salt}");

        Service.CreateSessionState(
            mockContext.Object,
            ClientId,
            new Uri("https://rp.example/callback")
        );

        var setCookie = httpContext.Response.Headers.SetCookie.ToString();
        Assert.StartsWith("__Host-opbs=", setCookie, StringComparison.Ordinal);
        var attributes = setCookie.Split(';').Skip(1).Select(x => x.Trim()).ToArray();
        Assert.Contains("path=/", attributes);
        Assert.Contains("secure", attributes);
        Assert.DoesNotContain("domain=", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreateSessionState_WhenBrowserStateCookieExists_ReusesItWithoutSettingCookie()
    {
        var httpContext = new DefaultHttpContext();
        const string browserState = "existing-state";
        httpContext.Request.Headers.Cookie =
            $"{DefaultSessionStateService.BrowserStateCookieName}={browserState}";
        var mockContext = CreateContext(httpContext);

        SetupSalt();
        SetupDigest($"{ClientId} https://rp.example {browserState} {Salt}");

        var result = Service.CreateSessionState(
            mockContext.Object,
            ClientId,
            new Uri("https://rp.example/callback")
        );

        Assert.Equal($"{Digest}.{Salt}", result);
        Assert.True(StringValues.IsNullOrEmpty(httpContext.Response.Headers.SetCookie));
    }

    [Fact]
    public void ClearBrowserState_DeletesCookie()
    {
        var httpContext = new DefaultHttpContext();
        var mockContext = CreateContext(httpContext);

        Service.ClearBrowserState(mockContext.Object);

        var setCookie = httpContext.Response.Headers.SetCookie.ToString();
        Assert.Contains($"{DefaultSessionStateService.BrowserStateCookieName}=", setCookie);
        Assert.Contains("expires=Thu, 01 Jan 1970", setCookie, StringComparison.OrdinalIgnoreCase);
    }
}
