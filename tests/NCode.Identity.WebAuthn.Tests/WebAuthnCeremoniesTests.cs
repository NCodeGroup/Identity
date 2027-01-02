// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Cose;
using NCode.Cose.Algorithms;
using NCode.Cose.Keys;
using NCode.Identity.WebAuthn.Algorithms;
using NCode.Identity.WebAuthn.TestSupport;
using NCode.Jose;
using NCode.Secrets;
using Xunit;

namespace NCode.Identity.WebAuthn.Tests;

public class WebAuthnCeremoniesTests
{
    private const string Origin = WebAuthnTestVectors.Origin;

    private static byte[] UserHandle { get; } = [1, 2, 3, 4, 5, 6, 7, 8];

    private DefaultWebAuthnCeremonies Ceremonies { get; }

    public WebAuthnCeremoniesTests()
    {
        var services = new ServiceCollection();
        services
            .AddSecretsLibrary()
            .AddJoseLibrary()
            .AddCoseLibrary()
            .AddCoseAlgorithm(CoseAlgorithms.Rs256);
        var provider = services.BuildServiceProvider();

        var converter = provider.GetRequiredService<ICoseKeyConverter>();
        Ceremonies = new DefaultWebAuthnCeremonies(converter, WebAuthnAlgorithms.CreateDefaults());
    }

    private static byte[] Decode(string hex) =>
        BinaryTextEncoding.DecodeToArray(hex, BinaryTextFormat.HexLower);

    private static string Encode(byte[] bytes) =>
        BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);

    private static WebAuthnRelyingParty CreateRelyingParty(
        string id = WebAuthnTestVectors.RelyingPartyId
    ) =>
        new()
        {
            Id = id,
            Name = "Example",
            Origin = Origin,
        };

    private static string CreateCredentialJson(byte[] credentialId, JsonObject response)
    {
        var id = Encode(credentialId);
        var credential = new JsonObject
        {
            ["id"] = id,
            ["rawId"] = id,
            ["type"] = "public-key",
            ["response"] = response,
        };
        return credential.ToJsonString();
    }

    private static string CreateVectorRegistration(WebAuthnTestVector vector) =>
        CreateCredentialJson(
            Decode(vector.CredentialId),
            new JsonObject
            {
                ["clientDataJSON"] = Encode(Decode(vector.RegistrationClientDataJson)),
                ["attestationObject"] = Encode(Decode(vector.AttestationObject)),
            }
        );

    private static string CreateVectorAuthentication(WebAuthnTestVector vector) =>
        CreateCredentialJson(
            Decode(vector.CredentialId),
            new JsonObject
            {
                ["clientDataJSON"] = Encode(Decode(vector.AuthenticationClientDataJson)),
                ["authenticatorData"] = Encode(Decode(vector.AuthenticatorData)),
                ["signature"] = Encode(Decode(vector.Signature)),
            }
        );

    private WebAuthnRegistrationResult VerifyVectorRegistration(WebAuthnTestVector vector) =>
        Ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = Decode(vector.RegistrationChallenge),
                Response = CreateVectorRegistration(vector),
            }
        );

    private WebAuthnAuthenticationResult VerifyVectorAuthentication(
        WebAuthnTestVector vector,
        WebAuthnRegisteredCredential registered
    ) =>
        Ceremonies.VerifyAuthentication(
            new WebAuthnAuthenticationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = Decode(vector.AuthenticationChallenge),
                Response = CreateVectorAuthentication(vector),
                UserHandle = ReadOnlyMemory<byte>.Empty,
                AllowedCredentials =
                [
                    new WebAuthnStoredCredential
                    {
                        Id = Decode(vector.CredentialId),
                        PublicKey = registered.PublicKey,
                        SignCount = 0,
                        IsBackupEligible = registered.IsBackupEligible,
                    },
                ],
            }
        );

    private string CreateRegistrationOptions(
        byte[] challenge,
        string relyingPartyId = WebAuthnTestVectors.RelyingPartyId
    ) =>
        Ceremonies.CreateRegistrationOptions(
            new WebAuthnRegistrationOptionsRequest
            {
                RelyingParty = CreateRelyingParty(relyingPartyId),
                User = new WebAuthnUser
                {
                    Id = UserHandle,
                    Name = "user@example.org",
                    DisplayName = "User",
                },
                Challenge = challenge,
            }
        );

    private string CreateAuthenticationOptions(byte[] challenge) =>
        Ceremonies.CreateAuthenticationOptions(
            new WebAuthnAuthenticationOptionsRequest
            {
                RelyingPartyId = WebAuthnTestVectors.RelyingPartyId,
                Challenge = challenge,
            }
        );

    private static byte[] NewChallenge()
    {
        var challenge = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(challenge);
        return challenge;
    }

    private WebAuthnRegisteredCredential Register(WebAuthnTestAuthenticator authenticator)
    {
        var challenge = NewChallenge();
        var options = CreateRegistrationOptions(challenge);
        var result = Ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = challenge,
                Response = authenticator.CreateRegistrationResponse(options, Origin),
            }
        );

        Assert.True(result.IsVerified);
        return result.Credential;
    }

    private WebAuthnRegistrationResult VerifyRegistration(WebAuthnTestAuthenticator authenticator)
    {
        var challenge = NewChallenge();
        var options = CreateRegistrationOptions(challenge);
        var response = authenticator.CreateRegistrationResponse(options, Origin);
        return Ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = challenge,
                Response = response,
            }
        );
    }

    private WebAuthnAuthenticationResult Authenticate(
        WebAuthnTestAuthenticator authenticator,
        WebAuthnRegisteredCredential registered,
        uint storedSignCount,
        ReadOnlyMemory<byte> userHandle = default
    )
    {
        var challenge = NewChallenge();
        var options = CreateAuthenticationOptions(challenge);
        return Ceremonies.VerifyAuthentication(
            new WebAuthnAuthenticationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = challenge,
                Response = authenticator.CreateAuthenticationResponse(options, Origin),
                UserHandle = userHandle.IsEmpty ? UserHandle : userHandle,
                AllowedCredentials =
                [
                    new WebAuthnStoredCredential
                    {
                        Id = registered.Id,
                        PublicKey = registered.PublicKey,
                        SignCount = storedSignCount,
                        IsBackupEligible = registered.IsBackupEligible,
                    },
                ],
            }
        );
    }

    #region Vector Tests

    public static TheoryData<string> VectorNames =>
        ["NoneEs256", "PackedEs384", "PackedEs512", "PackedRs256"];

    private static WebAuthnTestVector GetVector(string name) =>
        name switch
        {
            "NoneEs256" => WebAuthnTestVectors.NoneEs256,
            "PackedEs384" => WebAuthnTestVectors.PackedEs384,
            "PackedEs512" => WebAuthnTestVectors.PackedEs512,
            "PackedRs256" => WebAuthnTestVectors.PackedRs256,
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void VerifyRegistration_WithASpecificationVector_Verifies(string name)
    {
        var vector = GetVector(name);

        var result = VerifyVectorRegistration(vector);

        Assert.True(result.IsVerified, result.Error);
        Assert.Equal(Decode(vector.CredentialId), result.Credential.Id.ToArray());
    }

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void VerifyAuthentication_WithASpecificationVector_Verifies(string name)
    {
        var vector = GetVector(name);
        var registered = VerifyVectorRegistration(vector);
        Assert.True(registered.IsVerified, registered.Error);

        var result = VerifyVectorAuthentication(vector, registered.Credential);

        Assert.True(result.IsVerified, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithACrossOriginVector_IsRefused()
    {
        var result = VerifyVectorRegistration(WebAuthnTestVectors.CrossOriginEs256);

        Assert.Equal(WebAuthnErrors.CrossOrigin, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithATopOriginVector_IsRefused()
    {
        var result = VerifyVectorRegistration(WebAuthnTestVectors.TopOriginEs256);

        Assert.Equal(WebAuthnErrors.CrossOrigin, result.Error);
    }

    [Fact]
    public void VerifyAuthentication_WithACrossOriginVector_IsRefused()
    {
        var registered = VerifyVectorRegistration(WebAuthnTestVectors.NoneEs256);
        var vector = WebAuthnTestVectors.CrossOriginEs256;

        var result = VerifyVectorAuthentication(vector, registered.Credential!);

        Assert.Equal(WebAuthnErrors.CrossOrigin, result.Error);
    }

    [Fact]
    public void VerifyAuthentication_WithATopOriginVector_IsRefused()
    {
        var registered = VerifyVectorRegistration(WebAuthnTestVectors.NoneEs256);
        var vector = WebAuthnTestVectors.TopOriginEs256;

        var result = VerifyVectorAuthentication(vector, registered.Credential!);

        Assert.Equal(WebAuthnErrors.CrossOrigin, result.Error);
    }

    #endregion

    #region Registration Tests

    [Fact]
    public void CreateRegistrationOptions_WithDefaults_ListsEs256First()
    {
        var options = JsonElement.Parse(CreateRegistrationOptions(NewChallenge()));

        var first = options.GetProperty("pubKeyCredParams")[0];

        Assert.Equal(WebAuthnAlgorithms.Es256, first.GetProperty("alg").GetInt32());
        Assert.Equal("public-key", first.GetProperty("type").GetString());
        Assert.Equal("none", options.GetProperty("attestation").GetString());
    }

    [Fact]
    public void VerifyRegistration_WithTheAuthenticatorsResponse_Verifies()
    {
        using var authenticator = new WebAuthnTestAuthenticator();

        var registered = Register(authenticator);

        Assert.Equal(authenticator.CredentialId.ToArray(), registered.Id.ToArray());
        Assert.Equal(WebAuthnAlgorithms.Es256, registered.Algorithm);
        Assert.Contains("internal", registered.Transports);
    }

    [Fact]
    public void VerifyRegistration_WithTheTypeOfASignIn_IsRefusedAsWrongType()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            ClientDataMutator = json =>
                json.Replace("webauthn.create", "webauthn.get", StringComparison.Ordinal),
        };

        var result = VerifyRegistration(authenticator);

        Assert.Equal(WebAuthnErrors.WrongType, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithoutUserPresence_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator { IsUserPresent = false };

        var result = VerifyRegistration(authenticator);

        Assert.Equal(WebAuthnErrors.UserNotPresent, result.Error);
    }

    [Fact]
    public void VerifyRegistration_BackedUpWithoutBackupEligibility_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            IsBackupEligible = false,
            IsBackedUp = true,
        };

        var result = VerifyRegistration(authenticator);

        Assert.Equal(WebAuthnErrors.InvalidBackupFlags, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithAnUnregisteredAlgorithm_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator { CoseAlgorithm = -47 };

        var result = VerifyRegistration(authenticator);

        Assert.Equal(WebAuthnErrors.UnsupportedAlgorithm, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithAKeyItsAlgorithmRefuses_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator { CoseAlgorithm = -35 };

        var result = VerifyRegistration(authenticator);

        Assert.Equal(WebAuthnErrors.InvalidPublicKey, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithACredentialIdOf1024Bytes_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator(credentialIdLength: 1024);

        var result = VerifyRegistration(authenticator);

        Assert.Equal(WebAuthnErrors.CredentialIdTooLong, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithACredentialIdOf1023Bytes_Verifies()
    {
        using var authenticator = new WebAuthnTestAuthenticator(credentialIdLength: 1023);

        var result = VerifyRegistration(authenticator);

        Assert.True(result.IsVerified, result.Error);
    }

    [Fact]
    public void VerifyAuthentication_WithoutUserPresence_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator { UserHandle = UserHandle };
        var registered = Register(authenticator);
        authenticator.IsUserPresent = false;

        var result = Authenticate(authenticator, registered, storedSignCount: 0);

        Assert.Equal(WebAuthnErrors.UserNotPresent, result.Error);
    }

    [Fact]
    public void VerifyAuthentication_WithAChangedBackupEligibility_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator { UserHandle = UserHandle };
        var registered = Register(authenticator);
        authenticator.IsBackupEligible = true;

        var result = Authenticate(authenticator, registered, storedSignCount: 0);

        Assert.Equal(WebAuthnErrors.BackupEligibilityChanged, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithAWrongChallenge_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        var options = CreateRegistrationOptions(NewChallenge());

        var result = Ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = NewChallenge(),
                Response = authenticator.CreateRegistrationResponse(options, Origin),
            }
        );

        Assert.Equal(WebAuthnErrors.ChallengeMismatch, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithAWrongOrigin_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            ClientDataMutator = json =>
                json.Replace(Origin, "https://evil.example", StringComparison.Ordinal),
        };
        var challenge = NewChallenge();
        var options = CreateRegistrationOptions(challenge);

        var result = Ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = challenge,
                Response = authenticator.CreateRegistrationResponse(options, Origin),
            }
        );

        Assert.Equal(WebAuthnErrors.OriginMismatch, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithAnotherRelyingPartyId_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator();
        var challenge = NewChallenge();
        var options = CreateRegistrationOptions(challenge, "example.net");

        var result = Ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = challenge,
                Response = authenticator.CreateRegistrationResponse(options, Origin),
            }
        );

        Assert.Equal(WebAuthnErrors.RelyingPartyMismatch, result.Error);
    }

    [Fact]
    public void VerifyRegistration_WithInvalidJson_IsRefusedAsMalformed()
    {
        var result = Ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = CreateRelyingParty(),
                Challenge = NewChallenge(),
                Response = "not json",
            }
        );

        Assert.Equal(WebAuthnErrors.MalformedResponse, result.Error);
    }

    #endregion

    #region Authentication Tests

    [Fact]
    public void VerifyAuthentication_WithACounterThatStaysAtFive_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            SignCount = 5,
            UserHandle = UserHandle,
        };
        var registered = Register(authenticator);

        var result = Authenticate(authenticator, registered, storedSignCount: 5);

        Assert.Equal(WebAuthnErrors.SignatureCounterNotAdvanced, result.Error);
    }

    [Fact]
    public void VerifyAuthentication_WithACounterOfSix_Verifies()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            SignCount = 6,
            UserHandle = UserHandle,
        };
        var registered = Register(authenticator);

        var result = Authenticate(authenticator, registered, storedSignCount: 5);

        Assert.True(result.IsVerified, result.Error);
        Assert.Equal(6u, result.Credential.SignCount);
    }

    [Fact]
    public void VerifyAuthentication_WithTwoZeroCounters_Verifies()
    {
        using var authenticator = new WebAuthnTestAuthenticator { UserHandle = UserHandle };
        var registered = Register(authenticator);

        var result = Authenticate(authenticator, registered, storedSignCount: 0);

        Assert.True(result.IsVerified, result.Error);
    }

    [Fact]
    public void VerifyAuthentication_WithAnotherCredential_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator { UserHandle = UserHandle };
        using var other = new WebAuthnTestAuthenticator { UserHandle = UserHandle };
        var registered = Register(authenticator);
        var otherRegistered = Register(other);

        var result = Authenticate(authenticator, otherRegistered, storedSignCount: 0);

        Assert.Equal(WebAuthnErrors.UnknownCredential, result.Error);
        Assert.NotEqual(registered.Id.ToArray(), otherRegistered.Id.ToArray());
    }

    [Fact]
    public void VerifyAuthentication_WithAWrongUserHandle_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator
        {
            UserHandle = new byte[] { 9, 9, 9 },
        };
        var registered = Register(authenticator);

        var result = Authenticate(authenticator, registered, storedSignCount: 0);

        Assert.Equal(WebAuthnErrors.UserHandleMismatch, result.Error);
    }

    [Fact]
    public void VerifyAuthentication_WithAKeyOfAnotherAuthenticator_IsRefused()
    {
        using var authenticator = new WebAuthnTestAuthenticator { UserHandle = UserHandle };
        using var other = new WebAuthnTestAuthenticator { UserHandle = UserHandle };
        var registered = Register(authenticator);
        var otherRegistered = Register(other);
        var forged = new WebAuthnRegisteredCredential
        {
            Id = registered.Id,
            PublicKey = otherRegistered.PublicKey,
            Algorithm = otherRegistered.Algorithm,
            SignCount = 0,
            Transports = [],
            IsUserVerified = true,
            IsBackupEligible = false,
            IsBackedUp = false,
            Aaguid = Guid.Empty,
        };

        var result = Authenticate(authenticator, forged, storedSignCount: 0);

        Assert.Equal(WebAuthnErrors.InvalidSignature, result.Error);
    }

    [Fact]
    public void CreateAuthenticationOptions_WithCredentials_ListsThem()
    {
        var options = Ceremonies.CreateAuthenticationOptions(
            new WebAuthnAuthenticationOptionsRequest
            {
                RelyingPartyId = WebAuthnTestVectors.RelyingPartyId,
                Challenge = NewChallenge(),
                AllowCredentials =
                [
                    new WebAuthnCredentialDescriptor
                    {
                        Id = new byte[] { 1, 2, 3 },
                        Transports = ["internal"],
                    },
                ],
            }
        );

        var json = JsonElement.Parse(options);
        var allowed = json.GetProperty("allowCredentials")[0];

        Assert.Equal("example.org", json.GetProperty("rpId").GetString());
        Assert.Equal("AQID", allowed.GetProperty("id").GetString());
        Assert.Equal("internal", allowed.GetProperty("transports")[0].GetString());
    }

    #endregion
}
