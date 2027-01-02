// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Cose.Algorithms;
using NCode.Jose;
using NCode.Secrets;
using Xunit;

namespace NCode.Identity.WebAuthn.Tests;

public class DefaultRegistrationTests
{
    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddSecretsLibrary().AddJoseLibrary().AddWebAuthnLibrary();
        return services.BuildServiceProvider();
    }

    private static byte[] Decode(string hex) =>
        BinaryTextEncoding.DecodeToArray(hex, BinaryTextFormat.HexLower);

    private static string Encode(byte[] bytes) =>
        BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);

    [Fact]
    public async Task AddWebAuthnLibrary_Always_RegistersEachAlgorithmWithCose()
    {
        await using var provider = CreateProvider();

        var algorithms = provider.GetServices<IWebAuthnSignatureAlgorithm>().ToList();
        var catalog = provider.GetRequiredService<ICoseAlgorithmCatalog>();

        Assert.Equal(4, algorithms.Count);
        foreach (var algorithm in algorithms)
        {
            Assert.True(catalog.TryGet(algorithm.Identifier, out _));
        }
    }

    [Fact]
    public async Task AddWebAuthnLibrary_Rs256Credential_Registers()
    {
        await using var provider = CreateProvider();
        var ceremonies = provider.GetRequiredService<IWebAuthnCeremonies>();
        var vector = WebAuthnTestVectors.PackedRs256;
        var id = Encode(Decode(vector.CredentialId));
        var response = new JsonObject
        {
            ["id"] = id,
            ["rawId"] = id,
            ["type"] = "public-key",
            ["response"] = new JsonObject
            {
                ["clientDataJSON"] = Encode(Decode(vector.RegistrationClientDataJson)),
                ["attestationObject"] = Encode(Decode(vector.AttestationObject)),
            },
        };

        var result = ceremonies.VerifyRegistration(
            new WebAuthnRegistrationVerificationRequest
            {
                RelyingParty = new WebAuthnRelyingParty
                {
                    Id = WebAuthnTestVectors.RelyingPartyId,
                    Name = "Example",
                    Origin = WebAuthnTestVectors.Origin,
                },
                Challenge = Decode(vector.RegistrationChallenge),
                Response = response.ToJsonString(),
            }
        );

        Assert.True(result.IsVerified, result.Error);
    }
}
