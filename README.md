# c2pa.net

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE.md)
[![c2pa-rs](https://img.shields.io/badge/c2pa--rs-0.92.10-informational)](https://github.com/contentauth/c2pa-rs/releases/tag/c2pa-c-ffi-v0.92.10)
[![NuGet](https://img.shields.io/nuget/v/ContentAuthenticity.svg)](https://www.nuget.org/packages/ContentAuthenticity/)
[![Target Framework](https://img.shields.io/badge/TFM-net10.0-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

.NET bindings for c2pa [Rust](https://github.com/contentauth/c2pa-rs) library.

## Description

This repository provides a .NET-friendly API surface over the native `c2pa_c` C ABI exposed by the upstream c2pa-rs project.

- **Interop bindings are generated automatically**: the build runs the `clangsharppinvokegenerator` .NET tool (ClangSharp P/Invoke Generator) against the `c2pa.h` header and emits platform-specific binding files under `lib/Bindings/*`. The dispatcher in `lib/C2paBindings.cs` selects the correct platform/architecture implementation at runtime.
- **Typed models are generated from JSON Schema for safety**: a cross-platform MSBuild target runs pinned quicktype to convert the C2PA Builder, Reader, Settings, and standard assertion schemas into committed `System.Text.Json` models. This keeps normal builds independent of Node.js while retaining compile-time checks and IntelliSense.

## Usage

The `Reader` and `Builder` classes have **strongly-typed models generated from JSON Schema**.

Reading and signing are now driven by an immutable `Context`, produced from a
`ContextBuilder`. The context owns shared configuration (settings, signer, HTTP
resolver, etc.) and is then handed to a `Reader` or
`Builder`. This keeps per-operation classes thin and lets you reuse one
configured context across many reads/signs.

### Read an asset and use the typed `ManifestStore`

```csharp
using ContentAuthenticity;

var assetPath = "./my-image.jpg";

// Build a context. Settings/HTTP resolver are optional; defaults are fine for
// most reads.
using var contextBuilder = new ContextBuilder();
// contextBuilder.SetHttpResolver(new HttpResolver()); // optional; see "Network access"
using var context = contextBuilder.Build();

// Attach the context to a Reader and feed it the asset.
using var reader = new Reader(context).WithFile(assetPath);

// Raw JSON (if you need it)
string json = reader.Json;

// Strongly-typed view of the manifest store
ManifestStore store = reader.Store;

Console.WriteLine($"Embedded: {reader.IsEmbedded}");
Console.WriteLine($"Active manifest: {store.ActiveManifest}");

if (store.Manifests.TryGetValue(store.ActiveManifest, out var manifest))
{
    Console.WriteLine($"Title: {manifest.Title}");
    Console.WriteLine($"Format: {manifest.Format}");

    // Example: if the manifest has a thumbnail resource reference, fetch it.
    if (manifest.Thumbnail is not null)
    {
        using var thumbOut = File.Create("./thumbnail.bin");
        reader.ResourceToStream(new Uri(manifest.Thumbnail.Identifier), thumbOut);
    }
}

// Round-trip back to JSON using the same schema-driven serializer options.
string roundTripped = store.ToJson();
```

If configuring a reader with an asset or a builder with a definition or archive
throws `C2paException`, the native call has consumed its handle. Dispose the
wrapper as usual (including with `using`), and create a new one to retry.

#### Lifetimes and callback failures

- `Dispose` is idempotent on `Context`, `ContextBuilder`, `Reader`, `Builder`
  and `C2paSettings`. Using a disposed or consumed wrapper throws
  `ObjectDisposedException`.
- Readers and builders keep the context's callbacks (signer, HTTP resolver,
  progress dispatch) alive, so you can dispose the context, its readers and
  its builders in any order. The callbacks are released once all of them are
  disposed.
- Exceptions thrown by your streams, signers, progress reporters or HTTP
  resolver never cross into native code. When such an exception makes the
  operation fail, the resulting `C2paException` carries it as
  `InnerException`. A progress reporter that throws stops the operation.
- A stream, signer or progress exception always fails the operation, even
  when the native SDK recovers from it. Without this, a failed read while
  hashing would be reported as a data-hash mismatch. A reader, or a builder
  whose state the failed callback changed, is released and later use throws
  `ObjectDisposedException`.
- HTTP resolver failures are best-effort because some fetches, such as OCSP,
  are optional. They fail the operation only when the SDK cannot continue
  without the fetched data.

#### Progress and cancellation

Reader and builder operations that read, verify, hash, sign or archive take
an optional `IProgress<OperationProgress>` and `CancellationToken`. These are
`Reader.Verify`, `Reader.WithFile`, `WithStream`, `WithFragment` and
`WithStreamAndManifest`, and `Builder.Sign`, `SignEmbeddable`,
`UpdateHashFromStream`, `AddIngredient`, `AddIngredientFromArchive`,
`WithArchive`, `ToArchive` and `WriteIngredientToArchive`:

```csharp
using ContentAuthenticity;
using ContentAuthenticity.Bindings; // C2paProgressPhase

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var progress = new Progress<OperationProgress>(p =>
    Console.WriteLine(p.IsIndeterminate
        ? $"{p.Phase}..."
        : $"{p.Phase}: {p.Current}/{p.Total} ({p.Fraction:P0})"));

using var context = new Context();
using var reader = new Reader(context).WithFile("./my-image.jpg", progress: progress, cancellationToken: cts.Token);
```

- `Report` is called synchronously on the thread running the operation.
  `Progress<T>` then posts its handler to the captured
  `SynchronizationContext` or the thread pool; implement
  `IProgress<OperationProgress>` directly to handle reports in order, or to
  stop the operation by throwing. `Current` counts steps within `Phase` up to
  `Total`. A `Total` of 0 means the step count is unknown (`IsIndeterminate`,
  `Fraction` is null), and 1 means a single step.
- A canceled token throws `OperationCanceledException` carrying that token.
  It is checked before the operation starts, at every progress report and
  before stream reads and writes and signer and HTTP resolver callbacks.
  Canceling one operation doesn't affect other operations on the same
  context, and the context stays usable.
- `Context.Cancel()` is context-wide and permanent: it stops those
  operations while they run on the context, and later ones throw
  `OperationCanceledException` before starting. Members that don't take a
  token, such as `WithDefinition` or `Reader.Json`, keep working.
  `IsCancellationRequested` reports whether it was called. Create a new
  context to continue.
- When cancellation interrupts a call that consumes native state, the wrapper
  is released like any other failure: a reader that was loading an asset, or a
  builder that was adding an ingredient, loading an archive or updating a
  hash, throws `ObjectDisposedException` afterwards. A canceled `Sign`,
  `SignEmbeddable`, `ToArchive` or `WriteIngredientToArchive` leaves the
  builder usable. A token canceled before the call starts throws without
  consuming anything.
- `IAsyncSigner.SignAsync` and `IHttpResolver.Resolve` receive the
  operation's token. The native SDK signs synchronously, so `IAsyncSigner` is a
  blocking bridge: `SignAsync` runs on the thread pool while the signing
  thread waits for it.
- Cancellation is polled, so no token registrations are created or need to be
  disposed.

Migrating from earlier versions:

| Before | Now |
| --- | --- |
| `ContextBuilder.SetProgressCallback(Func<C2paProgressPhase, uint, uint, int>)` | Pass `progress` and `cancellationToken` to each operation. |
| `IAsyncSigner.SignAsync(ReadOnlyMemory<byte>)` | `SignAsync(ReadOnlyMemory<byte>, CancellationToken)` |
| `IHttpResolver.Resolve(HttpResolverRequest)` | `Resolve(HttpResolverRequest, CancellationToken)` |

#### Network access

Remote manifests, OCSP responses and timestamps are fetched over HTTP. Settings
such as `verify.remote_manifest_fetch` (default true), `verify.ocsp_fetch`
(default false) and the signer's timestamp URL decide which requests are made,
whichever client sends them. `verify.max_manifest_response_size` (default
10 MiB) caps the remote manifests that are accepted. To read without network
access, set `{"verify":{"remote_manifest_fetch":false}}`.

- **Without a resolver** the native HTTP client sends the requests. It follows
  `core.allowed_network_hosts`, `core.allow_redirects` and
  `core.http_request_timeout_in_ms`, refuses requests to link-local and
  cloud-metadata addresses, and refuses redirects to loopback, private and
  other internal addresses.
- **With `ContextBuilder.SetHttpResolver`** the resolver sends every request
  instead, and none of those native settings or checks apply: the resolver
  decides which hosts, redirects, timeouts and response sizes it accepts.
  Resolver failures are best-effort, so a read or sign fails only when it
  can't continue without the response. It then throws a `C2paException` whose
  `InnerException` is the resolver's exception, or `OperationCanceledException`
  when the operation is canceled.
- **`new HttpResolver(httpClient)`** sends requests with `httpClient` exactly as
  it is configured, and never disposes it. Put your checks on the client: host
  and address checks in `SocketsHttpHandler.ConnectCallback`, which also runs
  for every redirect, and limits in `Timeout`, `MaxResponseContentBufferSize`
  and `MaxAutomaticRedirections`. The handler must support synchronous sends,
  as `SocketsHttpHandler` does for HTTP/1.1.
- **`new HttpResolver()`** uses a default `HttpClient`, which follows up to 50
  redirects to any address, buffers responses up to 2 GB, waits up to 100
  seconds and uses the system proxy. Use it only for URLs you trust.

When the URLs come from untrusted assets, start from the CLI sample's
[`GuardedHttpClient`](example/Cli/GuardedHttpClient.cs). It connects only to
public addresses, checking the addresses each host resolves to on the first
request and on every redirect, so loopback, private, link-local and
cloud-metadata endpoints can't be reached, even through a host name that
resolves to them. It applies the native client's limits of 10 seconds, 10 MiB
and 10 redirects, and doesn't use a proxy. Adapt it to add a host allow-list or
to reach a local timestamp server.

```csharp
using var httpClient = GuardedHttpClient.Create();
using var contextBuilder = new ContextBuilder();
contextBuilder.SetHttpResolver(new HttpResolver(httpClient));
using var context = contextBuilder.Build();
```

### Create a typed manifest definition and sign an asset

```csharp
using ContentAuthenticity;

// Build a minimal typed manifest definition.
var definition = new ManifestDefinition
{
    Title = "my-image.jpg",
    Format = "image/jpeg",
    InstanceId = Builder.GenerateInstanceID(),
    ClaimGeneratorInfo =
    [
        new ClaimGeneratorInfo { Name = "c2pa.net" }
    ],
};

// Provide a signer using either:
// - SignerInfo (simplest when you already have cert/key PEM strings), or
// - a custom class implementing ICallbackSigner (for external/HSM/remote signing).
// This example uses SignerInfo.
var signer = new SignerInfo(
    SigningAlg.Ps256,
    File.ReadAllText("./certs/rs256.pub"),
    File.ReadAllText("./certs/rs256.pem"),
    new Uri("https://timestamp.digicert.com"));

// Configure a context with the signer (and any other shared options).
using var contextBuilder = new ContextBuilder();
contextBuilder.SetSigner(signer);
contextBuilder.SetHttpResolver(new HttpResolver()); // optional
using var context = contextBuilder.Build();

// Attach the context to a Builder and apply the typed manifest definition.
using var builder = new Builder(context).WithDefinition(definition);
builder.AddAction(new ContentAuthenticity.Schema.ActionItemV2 { Action = "c2pa.edited" });

// Optional: add extra resources that the manifest may reference (thumbnails, etc.)
builder.AddResource("thumbnail", "./thumbnail.jpg");

var input = "./my-image.jpg";
var output = "./my-image.signed.jpg";

// Sign using the signer configured on the context.
builder.Sign(input, output);
```

#### File signing guarantees

`Sign(string input, string output, ...)` only reads `input`. It writes the
signed asset to a temporary file next to `output` and renames it into place
only after signing succeeds. So a failure or cancellation leaves an existing
`output` unchanged, doesn't create a missing one, and removes the temporary
file.

- An existing `output` is replaced only if you pass `overwrite: true`.
  Otherwise `Sign` throws `IOException`. That includes a file created at
  `output` while signing is in progress. On Unix this last check is best
  effort, because .NET checks for the file and renames in two steps.
- An `output` path that is the input path, after resolving relative paths,
  `..` segments and a final symbolic link, throws `ArgumentException`. With
  `overwrite: true`, `Sign` also tries an exclusive open of an existing
  `output`. It throws `IOException` if `output` is the input through another
  alias, such as a symlinked directory or a case-insensitive mount, or if
  another process holds it open. On Unix this check relies on advisory file
  locks, so it's best effort. It doesn't work on NFS, on file systems without
  lock support, or when `DOTNET_SYSTEM_IO_DISABLEFILELOCKING` is set. Even
  then the input is never partially overwritten, because the output is
  renamed into place: an undetected alias replaces the input with the
  complete signed file.
- `ToArchive(string path, bool overwrite = false, ...)` follows the same rules.
- The stream overloads write directly to the streams you pass and don't
  dispose them. If signing fails, the destination stream may hold partial
  output, so it's up to you whether to keep it.

> **Migration:** up to v0.92.8, `Sign(string, string)` and `ToArchive(string)`
> overwrote existing files, and `ToArchive` didn't truncate a longer file.
> Pass `overwrite: true` to keep replacing existing files.

### Verify an asset

`Reader.Verify` reports integrity and trust separately, based on the
validation results reported by the SDK for the context you pass in. An asset
without a manifest returns `VerificationStatus.Unsigned` instead of throwing.
Unparseable or unsupported assets and failed or empty remote-manifest fetches
throw `C2paException`, and the path overload throws the usual `System.IO`
exceptions (such as `FileNotFoundException`) when the file can't be opened, so
these are never mistaken for unsigned content. Pass `progress` and
`cancellationToken` to report progress or to stop a slow verification, such as
one waiting on a remote manifest. Canceling throws `OperationCanceledException`;
see [Progress and cancellation](#progress-and-cancellation).

```csharp
using ContentAuthenticity;

// Trust is only established against the anchors you configure.
using var contextBuilder = new ContextBuilder();
contextBuilder.SetSettings(File.ReadAllText("./trust-settings.json"));
using var context = contextBuilder.Build();

var result = Reader.Verify(context, "./my-image.signed.jpg");

Console.WriteLine($"Status: {result.Status}");       // Unsigned, NotVerified, Invalid, Valid or Trusted
Console.WriteLine($"Integrity: {result.Integrity}"); // NotChecked, Valid or Invalid
Console.WriteLine($"Trust: {result.Trust}");         // NotChecked, Trusted or Untrusted

foreach (var failure in result.Failures)
    Console.WriteLine($"{failure.Code}: {failure.Explanation}");

if (result.Status == VerificationStatus.Trusted)
    Console.WriteLine($"Signed by a trusted signer: {result.ActiveManifest?.SignatureInfo?.Issuer}");
```

- `Trust` is `NotChecked` when the SDK reported no trust outcome, for example
  when `verify.verify_trust` is `false`. It is never inferred from the
  presence of a manifest or the absence of failures.
- `Integrity` is `NotChecked` when the claim produced no validation codes, for
  example when `verify.verify_after_reading` is `false`. In that case, the
  SDK's own `validation_state` is `Invalid` even though nothing was checked.
  CAWG identity codes, which the SDK reports even then, don't count.
- `Valid` means the manifest and the asset are unchanged since signing, but the
  SDK didn't report the manifest as fully trusted. The signer may be untrusted
  or unchecked, or there may be a tolerated failure such as a CAWG identity or
  ingredient failure. Check `Trust` for the signer itself.
- Verification tells you who signed the provenance and whether the asset
  changed afterwards. It does not tell you whether the content, or the claims
  the signer made about it, are factually accurate.

### Advanced: Staple OCSP responses

Set `ISigner.OcspResponses` to embed pre-fetched, DER-encoded OCSP responses
in the signature. Supply them in certificate-chain order, with the signing
certificate's response first:

```csharp
using var contextBuilder = new ContextBuilder();
contextBuilder.SetSigner(new SignerInfo(
    SigningAlg.Ps256,
    File.ReadAllText("./certs/rs256.pub"),
    File.ReadAllText("./certs/rs256.pem"))
{
    OcspResponses =
    [
        File.ReadAllBytes("./signing-certificate-ocsp.der"),
        File.ReadAllBytes("./intermediate-ca-ocsp.der")
    ]
});
using var context = contextBuilder.Build();
```

Existing `ISigner` implementations default to no OCSP responses. A custom
`ICallbackSigner` can provide the same property. Each response must be non-empty;
an empty response throws `ArgumentException`. Fetch and refresh responses yourself,
creating a new context when they expire. When using `SigningOptions`, set
`OcspResponses` on `C2paSigner`.

### Advanced: Sign with an identity credential holder

Implement `ICredentialHolder` for callback-backed CAWG identity credentials, such
as credentials issued by an identity claims aggregator. Set `SignatureType` to the
credential's CAWG signature type and `ReserveSize` to its maximum signature size
in bytes. `Sign` receives the CBOR-encoded signer payload, writes the credential
signature into the supplied buffer, and returns the number of bytes written.

Pass your implementation as `credentialHolder` when configuring the context:

```csharp
var options = new SigningOptions
{
    C2paSigner = signer,
    ReferencedAssertions = ["c2pa.actions"],
    Roles = ["creator"],
    CredentialHolder = credentialHolder
};
using var contextBuilder = new ContextBuilder();
contextBuilder.SetSigner(options);
using var context = contextBuilder.Build();
```

The context retains the callback for its native lifetime. Keep any resources used
by your implementation available and usable from the signing thread until the
context and its builders are disposed. Negative return values, oversized results,
or callback exceptions cause signing to fail with `C2paException`. Supplying an
`IdentitySigner` as well emits both X.509 and callback-backed identity assertions.

### Advanced: Embed a manifest with your own asset writer

Prefer `Builder.Sign` unless you need to control embedding and patching yourself.
The context-based embeddable API replaces the older DataHash signing workflow:

| Older API | Preferred workflow |
| --- | --- |
| `DataHashedPlaceholder(reservedSize, format)` | `Placeholder(format)` uses the Context signer's reserve size. |
| `SignDataHashedEmbeddable(signer, dataHashJson, format, asset)` | Set exclusions, call `UpdateHashFromStream`, then `SignEmbeddable`. |
| `FormatEmbeddable(format, rawManifest)` | `builder.ComposeManifest(format, rawManifest)` for existing raw manifests. Placeholder and signed embeddable bytes are already formatted. |

The pinned native SDK deprecates these older APIs, so their managed wrappers have
been removed. Migrate signing workflows as shown above. Use `ComposeManifest` only
for raw `application/c2pa` bytes, not the already composed output of `Placeholder`
or `SignEmbeddable`.

This JPEG example uses the `signer` configured above and an unsigned input asset:

```csharp
using var contextBuilder = new ContextBuilder();
contextBuilder.SetSigner(signer);
using var context = contextBuilder.Build();
using var builder = new Builder(context).WithDefinition(new ManifestDefinition
{
    Title = "my-image.jpg",
    Format = "image/jpeg",
    InstanceId = Builder.GenerateInstanceID(),
    ClaimGeneratorInfo = [new ClaimGeneratorInfo { Name = "c2pa.net" }],
});
builder.AddAction(new ContentAuthenticity.Schema.ActionItemV2
{
    Action = "c2pa.created",
    DigitalSourceType = "http://cv.iptc.org/newscodes/digitalsourcetype/digitalCapture"
});

const string format = "image/jpeg";
const int insertOffset = 2;
byte[] source = File.ReadAllBytes("./my-image.jpg");
if (source.Length < 2 || source[0] != 0xff || source[1] != 0xd8)
    throw new InvalidDataException("Expected a JPEG SOI marker.");

byte[] placeholder = builder.Placeholder(format);
using var asset = new MemoryStream();
asset.Write(source.AsSpan(0, insertOffset));
asset.Write(placeholder);
asset.Write(source.AsSpan(insertOffset));

builder.SetDataHashExclusions([(insertOffset, (ulong)placeholder.Length)]);
asset.Position = 0;
builder.UpdateHashFromStream(asset, format);
byte[] signedManifest = builder.SignEmbeddable(format);
if (signedManifest.Length != placeholder.Length)
    throw new InvalidOperationException("Signed manifest must fit the placeholder exactly.");

asset.Position = insertOffset;
asset.Write(signedManifest);
File.WriteAllBytes("./my-image.signed.jpg", asset.ToArray());
```

Keep the same builder from placeholder creation through signing: it retains the
reserved size. Both returned byte arrays are already formatted for embedding.
Embedding is format-specific; the JPEG insertion above is not suitable for other
containers or replacing an existing manifest. For MP4/BMFF, use a container-aware
writer to insert the placeholder box and maintain offsets, then hash, sign, and
patch it. Omit `SetDataHashExclusions` for BMFF because the native SDK excludes
the manifest box automatically.

See the [native embeddable API guide](c2pa-rs/docs/embeddable-api.md) for details.

### Native interop

The generated P/Invoke layer in `ContentAuthenticity.Bindings` is internal. Use
the managed `Context`, `Reader`, `Builder`, `Settings` and signer types instead
of native handles. Native strings are passed to the SDK as NUL-terminated UTF-8.

| Removed from the public API | Use instead |
| --- | --- |
| `ContentAuthenticity.Bindings.SigningAlg`, `C2paBuilderIntent`, `C2paDigitalSourceType`, `C2paHashType`, `C2paProgressPhase` | The same enums in the `ContentAuthenticity` namespace. |
| `C2paBindings`, native handle structs, and the implicit `Builder`/`Context` pointer conversions | The managed APIs above. |
| `C2pa.CheckError()` and `C2pa.SetError()` | Catch `C2paException` from managed calls. |
| `Utils.FromCString`, `Utils.FromCStringArray`, `GCHandleCollection`, `NativeMemoryManager<T>` | None; they were internal helpers. |
| `JsonExtensions.AssertionTypeConverter` | `JsonExtensions.JsonSerializerOptions()`, which registers it. |

## Prerequisites

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later
- [Rust toolchain](https://rustup.rs/) (for building the native c2pa-rs library)
- [Git](https://git-scm.com/) with submodule support
- [ClangSharp](https://github.com/dotnet/ClangSharp)
- [Node.js 20.19 or later](https://nodejs.org/) (only when regenerating schema models)

### Alpine Linux / musl

The NuGet package includes a separate `linux-musl-x64` native library for Alpine
and compatible musl-based x64 systems. Publish applications with
`dotnet publish -r linux-musl-x64`; the normal `linux-x64` native asset requires
glibc and cannot be substituted. Use a supported .NET 10 musl runtime and its
system dependencies, including musl's `libgcc` package for unwind support. The
native library is cross-compiled against musl 1.2.5 and exercised on Alpine 3.22.

TODO: Add `linux-musl-arm64` with a matching cross-toolchain and a native ARM64
Alpine package-consumer test. GNU/Linux ARM64 support does not imply musl ARM64 support.

## Development

### 1. Clone the Repository

```bash
git clone --recurse-submodules https://github.com/duggaraju/c2pa.net.git
cd c2pa.net
```

If you've already cloned the repository without submodules, initialize them:

```bash
git submodule update --init --recursive
```

### 2. Update Submodule to Specific Release Tag

The c2pa-rs submodule is automatically updated by a GitHub Actions workflow that monitors the upstream repository for new C FFI release tags matching the pattern `c2pa-c-ffi-vx.x.x`. When a new tag is detected, the workflow:

1. Updates the submodule to point to the new tag
2. Refreshes `lib/Cargo.lock` for the new submodule manifests
3. Creates a pull request with the update details
4. Includes the tag information and release notes link in the PR description

The workflow runs automatically every 6 hours, but can also be triggered manually:

```bash
# Go to Actions tab in GitHub UI
# Select "Update c2pa-rs Submodule" workflow
# Click "Run workflow"
# Optionally specify a specific tag (e.g., c2pa-c-ffi-v0.75.21)
```

**Manual Update (if needed):**

If you need to manually update the submodule to a specific release tag:

```bash
# Navigate to the submodule directory
cd c2pa-rs

# Fetch all tags from the remote repository
git fetch --tags

# List available c2pa-c-ffi tags
git tag -l 'c2pa-c-ffi-v*'

# Checkout to a specific release tag (replace with desired version)
git checkout c2pa-c-ffi-v0.75.21

# Return to the root directory
cd ..

# Refresh the locked Rust dependency versions for the new submodule
dotnet msbuild lib/ContentAuthenticity.csproj -t:UpdateCargoLockFile

# Commit the submodule update
git add c2pa-rs lib/Cargo.lock
git commit -m "Update c2pa-rs submodule to c2pa-c-ffi-v0.75.21"
```

The upstream `c2pa-rs` submodule does not track `Cargo.lock`, so this repository
commits `lib/Cargo.lock`. Native builds copy it into the submodule and run Cargo
with `--locked`, so every platform builds the same dependency versions.
`UpdateCargoLockFile` keeps existing versions that still satisfy the updated
manifests; run `cargo update` in `c2pa-rs` and copy its `Cargo.lock` back to
`lib/Cargo.lock` to intentionally move all dependencies to their latest
compatible versions.

### 2a. Update Schemas and Regenerate Models

When you move to a newer C2PA spec or c2pa-rs release, use this workflow to refresh schema-based types and standard assertions.

1. Update the c2pa-rs submodule (as above) to the target tag.
2. Update the standard assertions schema to the new spec version by replacing:

    - `schemas/c2pa-standard-assertions.schema.json`

3. Build once to export the Builder, Reader, and Settings schemas from c2pa-rs:

```bash
dotnet build
```

4. Regenerate all committed C# models. The project uses quicktype 27.0.0 by default:

```bash
dotnet build lib/ContentAuthenticity.csproj -t:GenerateModels
```

The generation targets are incremental: a model is regenerated only when its schema is newer than the generated file, so changing the quicktype version or flavor does nothing by itself. Add `-p:ForceGenerateModels=true` to regenerate every model regardless of timestamps (CI uses it to verify that the committed models are current).

To regenerate C# from schemas that have already been exported, without rebuilding the Rust library:

```bash
dotnet build lib/ContentAuthenticity.csproj -t:GenerateSchemaModels
```

To test another quicktype release explicitly:

```bash
dotnet build lib/ContentAuthenticity.csproj -t:GenerateModels -p:ForceGenerateModels=true -p:QuicktypeVersion=<version>
```

The C# flavor is pinned with `QuicktypeCSharpVersion` (`8`), so a new quicktype default can't change the output. quicktype 27 defaults to C# 15 records with `required` members, and `System.Text.Json` rejects JSON that lacks a required member. Pass `-p:QuicktypeCSharpVersion=<version>` (with `-p:ForceGenerateModels=true`) to compare another flavor.

5. Validate and inspect changes:

```bash
dotnet build
dotnet test --filter "FullyQualifiedName~SchemaModelRoundTripTests"
dotnet test --filter "FullyQualifiedName~StandardAssertionsSchemaSyncTests"
dotnet test --filter "FullyQualifiedName~ReaderTests.JsonRoundTrip_ShouldPreserveDataIntegrity"
```

6. Commit updated artifacts together, including `lib/Schema/*.cs`.

Note: `lib/Bindings/*.cs` and `lib/Schema/*.cs` are generated and should not be edited manually.

### 3. Build the Project

#### Option 1: Using .NET CLI (Recommended)

```bash
# Build the entire solution
dotnet restore && dotnet tool restore
dotnet build

# Build
dotnet build
# or build in Release Mode.
dotnet build --configuration Release

```

#### Option 2: Using Visual Studio

1. Open `c2pa.net.sln` in Visual Studio
2. Select the desired configuration (Debug/Release) and platform (x64)
3. Build → Build Solution (Ctrl+Shift+B)

### 4. Run Tests

```bash
# Run all tests
dotnet test

# Run tests with verbose output
dotnet test --verbosity normal
```

### 5. Run Example

```bash
# Navigate to the example CLI project
cd example/Cli

# Run the example
dotnet run
```
### 6. Package

Create a nuget package for publishing.

```bash
cd lib
dotnet pack
```

#### Cross-compiling macOS ARM64 on Intel macOS

CI uses `macos-15-intel` to build and package both `osx-x64` and `osx-arm64`,
one architecture per job so the two Rust builds run in parallel. CI runs
BenchmarkDotNet (`BenchmarkTests`) only on Linux x64. Intel macOS also skips
the slow memory-leak and timing tests (`PerformanceTests`), which still run
on Windows, Linux and in the optional native Apple Silicon job. Enable
`test_macos_arm64` in a manual CI/CD workflow dispatch to run that job.
Pull requests and releases do not require a macOS ARM64 runner.

Current ClangSharp native packages do not support Intel macOS. CI generates
bindings on Linux x64 (the same LP64 C ABI) in a separate `Generate Bindings`
job and transfers them to the macOS job, so macOS starts without waiting for
the Windows and Linux builds. That job runs
`dotnet msbuild lib/ContentAuthenticity.csproj -t:GenerateBindings -p:HeaderOnly=true`,
which runs a metadata-only `cargo check` to write `c2pa.h` instead of building
the native library. For an Intel macOS build, download the `macos-bindings`
artifact from the **same commit**, extract it into `lib/Bindings`, then run the
following to build, test and package `osx-x64` and cross-compile `osx-arm64` in
one build (CI builds the two in separate jobs instead):

```bash
rustup target add aarch64-apple-darwin
dotnet restore -p:SkipBindingGeneration=true
dotnet build --configuration Release -p:SkipBindingGeneration=true -p:BuildArm64=true
dotnet test --configuration Release --no-build
dotnet pack lib/ContentAuthenticity.csproj --configuration Release --no-build \
  -p:SkipBindingGeneration=true -p:BuildArm64=true
```

To build only the ARM64 library on Intel, as the CI `arm64-cross` job does, set
`-p:HostArchitectureName=arm64` instead of `-p:BuildArm64=true`.

Keep Xcode command-line tools installed for Apple's SDK and cross-linker.
The ARM64 library is cross-compiled, not executed on Intel.

#### Cross-compiling musl x64 on Ubuntu

`BuildLinuxMusl` defaults to `false` for local builds. The GitHub Actions Ubuntu
x64 job explicitly enables it to build and package both GNU and musl binaries.
No container is used to compile Rust; Docker is only needed for the Alpine
package-consumer check.

For an optional local cross-build, install the Rust musl target and the complete
[Bootlin musl toolchain](https://toolchains.bootlin.com/releases_x86-64.html)
from the repository root. The installer pins `x86-64--musl--stable-2025.08-1`
(GCC 14.3.0, musl 1.2.5) and verifies its SHA-256 before extraction. It requires
an x64 Linux host, `curl`, `tar`, `xz`, and `sha256sum`, and an empty destination:

```bash
rustup target add x86_64-unknown-linux-musl
bash .github/scripts/install-musl-toolchain.sh artifacts/toolchains/musl
export PATH="$PWD/artifacts/toolchains/musl/bin:$PATH"
dotnet build --configuration Release -p:BuildLinuxMusl=true
dotnet pack lib/ContentAuthenticity.csproj --configuration Release --no-build \
  --output artifacts/packages -p:BuildLinuxMusl=true -p:PackageVersion=0.0.0-local
docker run --rm --platform linux/amd64 \
  --volume "$PWD:/workspace" --workdir /workspace \
  mcr.microsoft.com/dotnet/sdk:10.0-alpine3.22 \
  sh .github/scripts/test-musl-package.sh 0.0.0-local
```

Pass `BuildLinuxMusl=true` consistently to build and pack. `--no-build` never
compiles Rust; it requires the existing output for the selected configuration
under `c2pa-rs/target/x86_64-unknown-linux-musl/`. Missing artifacts or unsupported
build hosts fail explicitly. Ordinary builds do not need any musl tooling.

The musl build uses the same committed `lib/Cargo.lock` and Cargo `--locked`
mode as the normal native build.

The cross-build invokes Cargo separately with `-C target-feature=-crt-static`,
preserving existing `RUSTFLAGS` (or `CARGO_ENCODED_RUSTFLAGS`). Target-specific
linker, C/C++ compiler, and archiver settings apply only to this invocation.
All target dependencies use musl, while build scripts and procedural macros run
on the Ubuntu host. Installing Ubuntu's `musl-tools` alone is not equivalent:
the compiler's unwind/runtime libraries must also be built for musl.

`IncludeLinuxMusl` defaults to the value of `BuildLinuxMusl`. To package an
externally built binary without cross-compiling, leave `BuildLinuxMusl=false`
and set `IncludeLinuxMusl=true` plus `LinuxMuslLibraryPath` to that binary.
ClangSharp and schema generation continue using the normal host targets.
CI consumes the produced NuGet package in Alpine and checks eager symbol
resolution and a sign/read round trip for both portable and RID-specific
published output before uploading it.


## Project Structure

- `lib/` - Main .NET library (`ContentAuthenticity`), with internal P/Invoke bindings generated from `c2pa.h`
- `tests/` - Unit and integration tests
- `example/` - Example CLI application demonstrating usage
- `c2pa-rs/` - Git submodule containing the Rust c2pa library

## Troubleshooting

### Common Issues

1. **Missing c2pa_c.dll**: Ensure the Rust library is built first:

   ```bash
   cd c2pa-rs
   cargo build --release -p c2pa-c-ffi --no-default-features --features "rust_native_crypto, file_io"
   ```

2. **Missing Rust Tooling**: Ensure that you have cargo installed and right  toolset present (e.g cross compiling for ARM64):

   ```bash
   rustup target add aarch64-unknown-linux-gnu
   ```

3. **Submodule not initialized**: If you see build errors related to missing Rust code:

   ```bash
   git submodule update --init --recursive
   ```

## Contributing

1. Fork the repository
2. Create a feature branch
3. Update the submodule to the appropriate c2pa-rs version if needed
4. Make your changes
5. Run tests to ensure everything works
6. Submit a pull request
