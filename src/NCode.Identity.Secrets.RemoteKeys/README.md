# NCode.Identity.Secrets.RemoteKeys

The [NCode.Secrets](https://github.com/NCodeGroup/Secrets#readme) remote key providers of NCode.Identity's hosts: one
call registers AWS KMS, Azure Key Vault, Google Cloud KMS and the key ring, which reaches the keys a TPM or an HSM holds
through the operating system's key stores, each when its configuration section exists, validated when the host starts.

## Registration

`secretsLibrary.AddRemoteKeyProvidersIfConfigured(configuration)` registers on the secrets library's builder each
provider whose section exists:

- `SecretProtection:RemoteKeyProviders:AwsKms` registers the AWS KMS provider.
- `SecretProtection:RemoteKeyProviders:AzureKeyVault` registers the Azure Key Vault provider.
- `SecretProtection:RemoteKeyProviders:GoogleCloudKms` registers the Google Cloud KMS provider.
- `SecretProtection:RemoteKeyProviders:KeyRing` registers the key ring provider, whose `Stores:<store>` entries name the
  key stores of the operating system: a Windows CNG key storage provider, or an OpenSSL provider such as `tpm2` or
  `pkcs11` on Linux.

A host whose configuration holds none of the sections registers no provider.

## Related Packages

- `NCode.Secrets.AwsKms`, `NCode.Secrets.AzureKeyVault`, `NCode.Secrets.GoogleCloudKms` and `NCode.Secrets.KeyRing` are
  the NCode.Secrets provider packages this package registers.
- `NCode.Identity.Secrets.AwsKms`, `.AzureKeyVault` and `.GoogleCloudKms` hold the key wrappers over the same services.

## Documentation

- [NCode.Identity](https://github.com/NCodeGroup/Identity#readme), the family's overview: what it is, its packages and
  how they compose.
- [ADR-1542](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1542-each-key-management-service-has-a-key-wrapper-package-in-ncode-identity-that-uses-its-ncode-secrets-providers-client-and-applies-key-residency-to-both.md):
  each key management service has a key wrapper package in NCode.Identity that uses its NCode.Secrets provider's client
  and applies key residency to both roles.
- NCode.Identity is pre-release: its API, settings and stored formats change without a deprecation cycle
  ([ADR-1025](https://github.com/NCodeGroup/Identity/blob/main/docs/decisions/1025-the-family-is-greenfield-and-pre-release-tracks-its-public-api-and-models-auth0-parity-plus.md)).
