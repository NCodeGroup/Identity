// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.DataContracts;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

public sealed class LocalAccountCredentialQueriesTests
{
    private static IReadOnlyList<PersistedLocalAccountCredential> Credentials { get; } =
    [
        Create("credential-1", "totp"),
        Create("credential-2", "passkey"),
        Create("credential-3", "TOTP"),
        Create("credential-4", "totp"),
    ];

    private static PersistedLocalAccountCredential Create(string credentialId, string kind) =>
        new()
        {
            TenantId = "tenant-1",
            LocalAccountId = "account-1",
            CredentialId = credentialId,
            Kind = kind,
            Name = "Phone",
            CreatedWhen = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero),
            Data = default,
            ConcurrencyToken = "token-1",
        };

    #region OfKind Tests

    [Fact]
    public void OfKind_MixedKinds_KeepsTheKindInTheStoresOrder()
    {
        var selected = Credentials.OfKind("totp");

        Assert.Equal(
            ["credential-1", "credential-4"],
            selected.Select(credential => credential.CredentialId)
        );
    }

    #endregion

    #region FindOrDefault Tests

    [Fact]
    public void FindOrDefault_HeldCredential_ReturnsIt()
    {
        var found = Credentials.FindOrDefault("credential-2");

        Assert.Same(Credentials[1], found);
    }

    [Theory]
    [InlineData("credential-9")]
    [InlineData("CREDENTIAL-1")]
    public void FindOrDefault_AnotherIdentifier_ReturnsNull(string credentialId)
    {
        var found = Credentials.FindOrDefault(credentialId);

        Assert.Null(found);
    }

    #endregion
}
