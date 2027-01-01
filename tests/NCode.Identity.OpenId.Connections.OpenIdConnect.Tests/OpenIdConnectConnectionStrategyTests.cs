// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Tests;

public class OpenIdConnectConnectionStrategyTests : BaseTests
{
    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private const string Issuer = "https://idp.example";

    private FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UnixEpoch);

    private Mock<OpenIdConnectProvider> CreateProviderMock()
    {
        var metadataResolver = CreateStrictMock<IProviderMetadataResolver>();
        var keySetResolver = CreateStrictMock<IProviderKeySetResolver>();
        var credentialProvider = CreateStrictMock<IConnectionCredentialProvider>();
        return CreateStrictMock<OpenIdConnectProvider>(
            metadataResolver.Object,
            keySetResolver.Object,
            credentialProvider.Object,
            NullLogger<OpenIdConnectProvider>.Instance
        );
    }

    private OpenIdConnectConnectionStrategy CreateStrategy(
        IConnectionClaimMappingValidator? validator = null,
        OpenIdConnectProvider? provider = null
    )
    {
        var claimMappingValidator =
            validator ?? CreateStrictMock<IConnectionClaimMappingValidator>().Object;
        var connectionProvider = provider ?? CreateProviderMock().Object;
        return new OpenIdConnectConnectionStrategy(
            claimMappingValidator,
            connectionProvider,
            TimeProvider
        );
    }

    private string? Validate(string optionsJson)
    {
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        return CreateStrategy().ValidateOptions(Json(optionsJson), settings.Object);
    }

    private ResolvedConnection CreateConnection(string optionsJson) =>
        new()
        {
            Connection = new ConnectionSignInProjection
            {
                TenantId = "acme",
                ConnectionId = "connection-1",
                Name = "corp",
                Strategy = "oidc",
                DisplayName = "Corp",
                IsEnabled = true,
                Options = Json(optionsJson),
                Settings = Json("{}"),
            },
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

    private RedirectSignInBeginContext CreateBeginContext(
        bool forceAuthentication = false,
        TimeSpan? maxAge = null
    ) =>
        new()
        {
            OpenIdContext = CreateStrictMock<OpenIdContext>().Object,
            Connection = CreateConnection(Options("")),
            CallbackUri = "https://acme.auth.test/account/connections/corp/callback",
            State = "state-1",
            ForceAuthentication = forceAuthentication,
            MaxAge = maxAge,
        };

    private static OpenIdProviderMetadata CreateMetadata(
        string authorizationEndpoint = $"{Issuer}/authorize"
    ) => new() { Issuer = Issuer, AuthorizationEndpoint = authorizationEndpoint };

    private async ValueTask<RedirectSignInStart> StartAsync(
        RedirectSignInBeginContext context,
        OpenIdProviderMetadata? metadata,
        CancellationToken cancellationToken
    )
    {
        var provider = CreateProviderMock();
        provider
            .Setup(x =>
                x.GetMetadataOrDefaultAsync(
                    context.Connection,
                    It.IsAny<OpenIdConnectConnectionOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(metadata)
            .Verifiable();

        return await CreateStrategy(provider: provider.Object)
            .BeginAsync(context, cancellationToken);
    }

    private static Dictionary<string, string> ParseQuery(string uri)
    {
        var query = uri[(uri.IndexOf('?') + 1)..];
        return query
            .Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => Uri.UnescapeDataString(parts[1]));
    }

    private static string Options(string members) =>
        $$"""{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"{{members}}}""";

    #region ValidateOptions Tests

    [Theory]
    [InlineData("")]
    [InlineData(""","scopes":["openid","profile"]""")]
    [InlineData(""","scopes":["profile","email","profile"]""")]
    public void ValidateOptions_WhenOptionsAreValid_IsAccepted(string members)
    {
        Assert.Null(Validate(Options(members)));
    }

    [Theory]
    [InlineData(
        """{"client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"http://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example/?a=b","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example/#a","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_authentication_method":"client_secret_basic"}""",
        "client_id: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"none"}""",
        "client_authentication_method: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1"}""",
        "client_authentication_method: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","client_secret":"x"}""",
        "client_secret: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","scopes":["a b"]}""",
        "scopes: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","scopes":"openid"}""",
        "scopes: "
    )]
    [InlineData("[]", "issuer: ")]
    public void ValidateOptions_WhenOptionsAreInvalid_IsRefusedWithTheMember(
        string optionsJson,
        string prefix
    )
    {
        var error = Validate(optionsJson);

        Assert.NotNull(error);
        Assert.StartsWith(prefix, error, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateOptions_WhenTheMappingIsInvalid_IsRefused()
    {
        var validator = CreateStrictMock<IConnectionClaimMappingValidator>();
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        validator
            .Setup(x => x.Validate(It.IsAny<JsonElement>(), settings.Object))
            .Returns("claim_mapping: invalid.")
            .Verifiable();
        var strategy = CreateStrategy(validator.Object);

        var error = strategy.ValidateOptions(
            Json(Options(""","claim_mapping":{"claims":{}}""")),
            settings.Object
        );

        Assert.Equal("claim_mapping: invalid.", error);
    }

    #endregion

    #region BeginAsync Tests

    [Fact]
    public async Task BeginAsync_WhenCalled_RedirectsWithCodeAndS256Challenge()
    {
        var context = CreateBeginContext();

        var metadata = CreateMetadata();
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.StartsWith($"{Issuer}/authorize?", start.RedirectUri, StringComparison.Ordinal);
        var query = ParseQuery(start.RedirectUri);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("c1", query["client_id"]);
        Assert.Equal(context.CallbackUri, query["redirect_uri"]);
        Assert.Equal("openid profile email", query["scope"]);
        Assert.Equal("state-1", query["state"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.False(query.ContainsKey("prompt"));
        Assert.False(query.ContainsKey("max_age"));

        var kept = start.KeptState.GetProperty("code_verifier").GetString();
        Assert.NotNull(kept);
        var keptBytes = SecureEncoding.ASCII.GetBytes(kept);
        var digest = SHA256.HashData(keptBytes);
        var challenge = BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
        Assert.Equal(challenge, query["code_challenge"]);
    }

    [Fact]
    public async Task BeginAsync_WhenTheEndpointHasAQuery_AppendsWithAmpersand()
    {
        var context = CreateBeginContext();

        var metadata = CreateMetadata($"{Issuer}/authorize?tenant=1");
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.StartsWith(
            $"{Issuer}/authorize?tenant=1&response_type=code&",
            start.RedirectUri,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task BeginAsync_WhenForceAuthentication_AsksForPromptLogin()
    {
        var context = CreateBeginContext(forceAuthentication: true);

        var metadata = CreateMetadata();
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.Equal("login", ParseQuery(start.RedirectUri)["prompt"]);
    }

    [Fact]
    public async Task BeginAsync_WhenMaxAgeIsSet_SendsMaxAge()
    {
        var context = CreateBeginContext(maxAge: TimeSpan.FromSeconds(300));

        var metadata = CreateMetadata();
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.Equal("300", ParseQuery(start.RedirectUri)["max_age"]);
        Assert.Equal(300, start.KeptState.GetProperty("max_age_seconds").GetInt64());
    }

    [Fact]
    public async Task BeginAsync_WhenCalled_KeepsTheNonceAndVerifier()
    {
        var context = CreateBeginContext();

        var metadata = CreateMetadata();
        var start = await StartAsync(context, metadata, CancellationToken.None);

        var query = ParseQuery(start.RedirectUri);
        var kept = start.KeptState;
        Assert.Equal(query["nonce"], kept.GetProperty("nonce").GetString());
        Assert.Equal(43, kept.GetProperty("code_verifier").GetString()?.Length);
        Assert.Equal(0, kept.GetProperty("started_at").GetInt64());
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("max_age_seconds").ValueKind);
    }

    [Fact]
    public async Task BeginAsync_WhenTheMetadataIsMissing_Throws()
    {
        var context = CreateBeginContext();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await StartAsync(context, null, CancellationToken.None)
        );
    }

    #endregion

    #region ValidateOptionsChange Tests

    [Fact]
    public void ValidateOptionsChange_WhenTheIssuerChangesWithDependents_IsRefused()
    {
        var strategy = CreateStrategy();

        var error = strategy.ValidateOptionsChange(
            Json(Options("")),
            Json(Options("").Replace("https://idp.example", "https://other.example")),
            hasDependents: true
        );

        Assert.Equal("issuer: cannot change while the connection has federated identities.", error);
    }

    [Fact]
    public void ValidateOptionsChange_WhenTheIssuerChangesWithoutDependents_IsAllowed()
    {
        var strategy = CreateStrategy();

        var error = strategy.ValidateOptionsChange(
            Json(Options("")),
            Json(Options("").Replace("https://idp.example", "https://other.example")),
            hasDependents: false
        );

        Assert.Null(error);
    }

    #endregion

    #region Parse Tests

    [Fact]
    public void Parse_WhenScopesLackOpenId_SendsOpenIdFirst()
    {
        var parsed = OpenIdConnectConnectionOptions.TryParse(
            Json(Options(""","scopes":["email","openid","email"]""")),
            out var options,
            out _
        );

        Assert.True(parsed);
        Assert.Equal(["openid", "email"], [.. options!.Scopes]);
    }

    [Fact]
    public void Parse_WhenScopesAreOmitted_UsesTheDefaults()
    {
        var parsed = OpenIdConnectConnectionOptions.TryParse(
            Json(Options("")),
            out var options,
            out _
        );

        Assert.True(parsed);
        Assert.Equal(["openid", "profile", "email"], [.. options!.Scopes]);
    }

    #endregion
}
