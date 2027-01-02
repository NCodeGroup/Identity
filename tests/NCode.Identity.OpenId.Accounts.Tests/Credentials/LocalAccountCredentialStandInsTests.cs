// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.DataContracts;

namespace NCode.Identity.OpenId.Accounts.Credentials;

public sealed class LocalAccountCredentialStandInsTests
{
    private sealed class StubProvider(params string[] kinds) : ILocalAccountStandInKindProvider
    {
        public IEnumerable<string> GetStandInKinds() => kinds;
    }

    private static PersistedLocalAccountCredential CreateCredential(string kind) =>
        new()
        {
            TenantId = "tenant-1",
            LocalAccountId = "account-1",
            CredentialId = $"credential-{kind}",
            Kind = kind,
            Name = "Name",
            CreatedWhen = DateTimeOffset.UnixEpoch,
            Data = default,
            ConcurrencyToken = "token-1",
        };

    [Fact]
    public void FindOrphaned_StandInsAlone_FindsThem()
    {
        var standIns = new LocalAccountCredentialStandIns([new StubProvider("recovery_code")]);
        var codes = CreateCredential("recovery_code");

        var orphaned = standIns.FindOrphaned([codes]);

        Assert.Same(codes, Assert.Single(orphaned));
    }

    [Fact]
    public void FindOrphaned_StandInBesideAnotherKind_FindsNone()
    {
        var standIns = new LocalAccountCredentialStandIns([new StubProvider("recovery_code")]);

        var orphaned = standIns.FindOrphaned([
            CreateCredential("recovery_code"),
            CreateCredential("totp"),
        ]);

        Assert.Empty(orphaned);
    }

    [Fact]
    public void FindOrphaned_NoProvider_FindsNone()
    {
        var standIns = new LocalAccountCredentialStandIns([]);

        var orphaned = standIns.FindOrphaned([CreateCredential("recovery_code")]);

        Assert.Empty(orphaned);
    }
}
