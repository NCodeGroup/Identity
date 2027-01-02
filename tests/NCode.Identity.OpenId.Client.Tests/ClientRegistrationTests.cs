// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using NCode.Secrets;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests;

public class ClientRegistrationTests
{
    private static ClientRegistration CreateRegistration(IReadOnlyList<string>? algorithms) =>
        new(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            IdTokenSigningAlgorithms = algorithms,
        };

    private static ClientRegistration CreateKeyManagementRegistration(
        IReadOnlyList<string>? algorithms
    ) =>
        new(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            IdTokenKeyManagementAlgorithms = algorithms,
        };

    private static ClientRegistration CreateContentEncryptionRegistration(
        IReadOnlyList<string>? algorithms
    ) =>
        new(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            IdTokenContentEncryptionAlgorithms = algorithms,
        };

    #region IdTokenSigningAlgorithms Tests

    [Fact]
    public void IdTokenSigningAlgorithms_WhenNotSet_ThenNull()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        );

        Assert.Null(registration.IdTokenSigningAlgorithms);
    }

    [Fact]
    public void IdTokenSigningAlgorithms_WhenValid_ThenRoundTripsInOrder()
    {
        var registration = CreateRegistration(["PS256", "ES256"]);

        Assert.Equal(["PS256", "ES256"], registration.IdTokenSigningAlgorithms);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void IdTokenSigningAlgorithms_WhenBlankEntry_ThenThrows(string entry)
    {
        Assert.Throws<ArgumentException>(() => CreateRegistration(["PS256", entry]));
    }

    [Fact]
    public void IdTokenSigningAlgorithms_WhenNullEntry_ThenThrows()
    {
        Assert.Throws<ArgumentException>(() => CreateRegistration(["PS256", null!]));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("NONE")]
    public void IdTokenSigningAlgorithms_WhenNone_ThenThrows(string entry)
    {
        Assert.Throws<ArgumentException>(() => CreateRegistration([entry]));
    }

    [Fact]
    public void IdTokenSigningAlgorithms_WhenDuplicate_ThenThrows()
    {
        Assert.Throws<ArgumentException>(() => CreateRegistration(["PS256", "ES256", "PS256"]));
    }

    #endregion

    #region IdTokenKeyManagementAlgorithms Tests

    [Fact]
    public void IdTokenKeyManagementAlgorithms_WhenNotSet_ThenNull()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        );

        Assert.Null(registration.IdTokenKeyManagementAlgorithms);
    }

    [Fact]
    public void IdTokenKeyManagementAlgorithms_WhenValid_ThenRoundTripsInOrder()
    {
        var registration = CreateKeyManagementRegistration(["RSA-OAEP-256", "ECDH-ES"]);

        Assert.Equal(["RSA-OAEP-256", "ECDH-ES"], registration.IdTokenKeyManagementAlgorithms);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void IdTokenKeyManagementAlgorithms_WhenBlankEntry_ThenThrows(string entry)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateKeyManagementRegistration(["RSA-OAEP-256", entry])
        );
    }

    [Fact]
    public void IdTokenKeyManagementAlgorithms_WhenDuplicate_ThenThrows()
    {
        Assert.Throws<ArgumentException>(() =>
            CreateKeyManagementRegistration(["RSA-OAEP-256", "ECDH-ES", "RSA-OAEP-256"])
        );
    }

    #endregion

    #region IdTokenContentEncryptionAlgorithms Tests

    [Fact]
    public void IdTokenContentEncryptionAlgorithms_WhenNotSet_ThenNull()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        );

        Assert.Null(registration.IdTokenContentEncryptionAlgorithms);
    }

    [Fact]
    public void IdTokenContentEncryptionAlgorithms_WhenValid_ThenRoundTripsInOrder()
    {
        var registration = CreateContentEncryptionRegistration(["A256GCM", "A128CBC-HS256"]);

        Assert.Equal(["A256GCM", "A128CBC-HS256"], registration.IdTokenContentEncryptionAlgorithms);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void IdTokenContentEncryptionAlgorithms_WhenBlankEntry_ThenThrows(string entry)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateContentEncryptionRegistration(["A256GCM", entry])
        );
    }

    [Fact]
    public void IdTokenContentEncryptionAlgorithms_WhenDuplicate_ThenThrows()
    {
        Assert.Throws<ArgumentException>(() =>
            CreateContentEncryptionRegistration(["A256GCM", "A128CBC-HS256", "A256GCM"])
        );
    }

    #endregion

    #region UserInfo Algorithm Tests

    private static ClientRegistration CreateUserInfoRegistration(
        IReadOnlyList<string>? signing = null,
        IReadOnlyList<string>? keyManagement = null,
        IReadOnlyList<string>? contentEncryption = null
    ) =>
        new(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            UserInfoSigningAlgorithms = signing,
            UserInfoKeyManagementAlgorithms = keyManagement,
            UserInfoContentEncryptionAlgorithms = contentEncryption,
        };

    [Fact]
    public void UserInfoAlgorithms_WhenNotSet_ThenNull()
    {
        var registration = CreateUserInfoRegistration();

        Assert.Null(registration.UserInfoSigningAlgorithms);
        Assert.Null(registration.UserInfoKeyManagementAlgorithms);
        Assert.Null(registration.UserInfoContentEncryptionAlgorithms);
    }

    [Fact]
    public void UserInfoAlgorithms_WhenValid_ThenRoundTripInOrder()
    {
        var registration = CreateUserInfoRegistration(
            signing: ["PS256", "ES256"],
            keyManagement: ["RSA-OAEP-256", "ECDH-ES"],
            contentEncryption: ["A256GCM", "A128CBC-HS256"]
        );

        Assert.Equal(["PS256", "ES256"], registration.UserInfoSigningAlgorithms);
        Assert.Equal(["RSA-OAEP-256", "ECDH-ES"], registration.UserInfoKeyManagementAlgorithms);
        Assert.Equal(
            ["A256GCM", "A128CBC-HS256"],
            registration.UserInfoContentEncryptionAlgorithms
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData("none")]
    [InlineData("PS256")]
    public void UserInfoSigningAlgorithms_WhenBlankNoneOrDuplicate_ThenThrows(string entry)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateUserInfoRegistration(signing: ["PS256", entry])
        );
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("RSA-OAEP-256")]
    public void UserInfoKeyManagementAlgorithms_WhenBlankOrDuplicate_ThenThrows(string entry)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateUserInfoRegistration(keyManagement: ["RSA-OAEP-256", entry])
        );
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("A256GCM")]
    public void UserInfoContentEncryptionAlgorithms_WhenBlankOrDuplicate_ThenThrows(string entry)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateUserInfoRegistration(contentEncryption: ["A256GCM", entry])
        );
    }

    #endregion

    #region BackchannelLogoutSessionRequired Tests

    [Fact]
    public void BackchannelLogoutSessionRequired_WhenNotSet_ThenFalse()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        );

        Assert.False(registration.BackchannelLogoutSessionRequired);
    }

    [Fact]
    public void BackchannelLogoutSessionRequired_WhenSet_ThenTrue()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            BackchannelLogoutSessionRequired = true,
        };

        Assert.True(registration.BackchannelLogoutSessionRequired);
    }

    #endregion

    #region RequirePushedAuthorizationRequests Tests

    [Fact]
    public void RequirePushedAuthorizationRequests_WhenNotSet_ThenFalse()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        );

        Assert.False(registration.RequirePushedAuthorizationRequests);
    }

    [Fact]
    public void RequirePushedAuthorizationRequests_WhenSet_ThenTrue()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            RequirePushedAuthorizationRequests = true,
        };

        Assert.True(registration.RequirePushedAuthorizationRequests);
    }

    #endregion

    #region DPoPKeyRing Tests

    [Fact]
    public void DPoPKeyRing_WhenNotSet_ThenNull()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        );

        Assert.Null(registration.DPoPKeyRing);
    }

    [Fact]
    public void DPoPKeyRing_WhenSet_ThenValue()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            DPoPKeyRing = "dpop",
        };

        Assert.Equal("dpop", registration.DPoPKeyRing);
    }

    #endregion

    #region DPoPBoundAccessTokens Tests

    [Fact]
    public void DPoPBoundAccessTokens_WhenNotSet_ThenFalse()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        );

        Assert.False(registration.DPoPBoundAccessTokens);
    }

    [Fact]
    public void DPoPBoundAccessTokens_WhenSet_ThenTrue()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            DPoPBoundAccessTokens = true,
        };

        Assert.True(registration.DPoPBoundAccessTokens);
    }

    #endregion

    #region Transport Tests

    [Fact]
    public void Transport_WhenNotSet_IsHost()
    {
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        );

        Assert.Equal(OpenIdClientTransports.Host, registration.Transport);
    }

    [Fact]
    public void Transport_WhenUnknown_Throws()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new ClientRegistration(
                "https://issuer.example",
                "client",
                OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
            )
            {
                Transport = "elsewhere",
            }
        );

        Assert.Equal("value", exception.ParamName);
    }

    [Fact]
    public async Task Credentials_WhenTheCallersListChangesAfterwards_KeepsTheAssignedKeys()
    {
        var services = new ServiceCollection();
        services.AddSecretsLibrary();
        await using var provider = services.BuildServiceProvider();
        var keyFactory = provider.GetRequiredService<ISecretKeyFactory>();
        using var rsa = RSA.Create(2048);
        var first = keyFactory.CreateRsa(new KeyMetadata { KeyId = "k1" }, rsa);
        var second = keyFactory.CreateRsa(new KeyMetadata { KeyId = "k2" }, rsa);
        List<SecretKey> callersList = [first];
        var registration = new ClientRegistration(
            "https://issuer.example",
            "client",
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretBasic
        )
        {
            Credentials = callersList,
        };

        callersList.Add(second);

        var credentials = registration.Credentials;
        Assert.NotNull(credentials);
        Assert.Same(first, Assert.Single(credentials));
    }

    #endregion
}
