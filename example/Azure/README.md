# Azure Artifact Signing sample

This sample signs an asset with a C2PA manifest using a certificate profile in
[Azure Artifact Signing](https://learn.microsoft.com/azure/artifact-signing/) (formerly
Trusted Signing). `TrustedSigner` implements `ICallbackSigner`: it hashes the claim
bytes locally and sends only the digest to the service.

## Usage

```bash
# Validate an asset (no Azure credentials needed)
dotnet run --project example/Azure -- <input-file>

# Sign an asset, then print the signed manifest store
dotnet run --project example/Azure -- <input-file> <output-file>
```

Signing authenticates with `DefaultAzureCredential`, for example after `az login`.
The identity needs the *Artifact Signing Certificate Profile Signer* role on the
certificate profile. `settings.json` holds the C2PA settings, including the trust
anchors used to validate the result.

## Configuration

Set the service details in `TrustedSignerConfiguration` in `Program.cs`:

| Property | Description |
| --- | --- |
| `EndpointUri` | Regional Artifact Signing endpoint, for example `https://eus.codesigning.azure.net/`. |
| `AccountName` | Artifact Signing account name. |
| `CertificateProfile` | Certificate profile name. |
| `Algorithm` | C2PA signing algorithm (see below). |
| `TimeAuthorityUrl` | Optional RFC 3161 time-stamping authority. |

### Supported algorithms

Artifact Signing certificate profiles use RSA keys, so only the C2PA RSASSA-PSS
algorithms are supported. The digest is computed with the hash that matches the
requested algorithm:

| `Algorithm` | Digest | Requested service algorithm |
| --- | --- | --- |
| `SigningAlg.Ps256` | SHA-256 | `PS256` |
| `SigningAlg.Ps384` | SHA-384 | `PS384` |
| `SigningAlg.Ps512` | SHA-512 | `PS512` |

`Es256`, `Es384`, `Es512` and `Ed25519` throw `NotSupportedException` when the
`TrustedSigner` is constructed, before any Azure client is created.

## Tests

`example/Azure.Tests` checks the requested algorithm and digest for each supported
algorithm, using a fake service client. It needs no Azure account:

```bash
dotnet test example/Azure.Tests
```