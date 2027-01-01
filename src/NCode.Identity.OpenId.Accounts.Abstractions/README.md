# NCode.Identity.OpenId.Accounts.Abstractions

The contracts of NCode.Identity's local accounts: the store seam (`ILocalAccountStore`, `ILocalAccountTransferStore`,
and `ILocalAccountCredentialStore` for second-factor credentials) and its named-store catalog, the persisted account,
its claims and its credentials, the password hasher (`IPasswordHasher`), the sign-in identifiers and their shadowing
rules, the account length limits (`AccountMaxLengths`), and the `LocalAccountLibrary` marker that the opt-in
local-account capabilities require.

## Registration

`builder.AddLocalAccountStore(factory)` extends the `IServiceBuilder<StoreManagerLibrary>` of a persistence package and
registers a store of your own under the name a local connection's `store` option selects; it returns
`IServiceBuilder<LocalAccountLibrary>`. The stores the family ships register themselves the same way.

A store keeps an account's claims as they are written. `LocalAccountClaimTypes.CanHold` says which types an account may
hold. The family's management API and configuration seeders refuse any other, such as `amr`, and its sign-in principal
and UserInfo response drop one that a store holds. A tenant transfer and the management API's claims route carry the
stored claims as they are.

## Related Packages

- `NCode.Identity.OpenId.Persistence.EntityFramework.Accounts` and `NCode.Identity.OpenId.Accounts.AspNetIdentity` are
  the stores.
- `NCode.Identity.OpenId.Accounts.Authentication` and `NCode.Identity.OpenId.Accounts.Management` are the capabilities
  built on the store.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1051](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1051-a-local-account-belongs-to-one-local-connection-behind-a-named-pluggable-store-seam.md):
  a local account belongs to one local connection behind a named, pluggable store seam.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
