# AGENTS.md — c2pa.net

## Build & Test

```bash
# Prerequisites: .NET 10.0 SDK, Rust toolchain, ClangSharp dotnet tool
# First time setup:
git submodule update --init --recursive
dotnet restore && dotnet tool restore

# Build (compiles Rust native lib via Cargo, generates bindings, then builds .NET)
dotnet build

# Run all tests
dotnet test

# Run a single test by name
dotnet test --filter "FullyQualifiedName~ReaderTests.TestMethod"

# Run tests in a specific class
dotnet test --filter "FullyQualifiedName~BuilderTests"

# Package for NuGet
cd lib && dotnet pack

# Refresh lib/Cargo.lock after changing the c2pa-rs submodule
dotnet msbuild lib/ContentAuthenticity.csproj -t:UpdateCargoLockFile
```

## Architecture

This is a .NET wrapper over the [c2pa-rs](https://github.com/contentauth/c2pa-rs) Rust library, exposed via a C FFI boundary. The build pipeline is:

1. **Cargo builds the native library** (`c2pa-rs/` submodule → `c2pa_c.dll`/`.so`/`.dylib`) with `--locked`, using the committed `lib/Cargo.lock` because upstream does not track one
2. **ClangSharp generates P/Invoke bindings** from `c2pa.h` → `lib/Bindings/*.cs`
3. **quicktype MSBuild target** (`dotnet build lib/ContentAuthenticity.csproj -t:GenerateModels`) converts exported JSON schemas into committed `System.Text.Json` model classes
4. **High-level API** (`lib/*.cs`) wraps unsafe native pointers in disposable managed classes

Key design patterns:
- `ContextBuilder` → immutable `Context` → passed to `Reader` or `Builder` (shared config, signer, HTTP resolver)
- Schema model generation is an explicit maintenance step; normal .NET builds compile the committed files without requiring Node.js
- Native memory is managed via `IDisposable` wrappers around raw `C2pa*` pointers
- `C2pa.CheckError()` reads the last native error string and throws `C2paException`
- `NativeLibraryResolver` uses a `[ModuleInitializer]` to resolve the correct platform-specific native binary at runtime
- `HostArchitectureName` (native target) defaults to the build process architecture so nested builds such as BenchmarkDotNet's match the test host. Pass it explicitly only to cross-compile (e.g. Windows x64 → arm64); cross-compiled CI jobs build/package only. Tests run on native runners, with `BenchmarkTests` limited to Linux x64 in CI.
- macOS CI builds on `macos-15-intel`, one architecture per job (`x64` tested except the slow `BenchmarkTests`/`PerformanceTests` classes, `arm64-cross` built and packaged with `HostArchitectureName=arm64`) so the two Rust builds run in parallel, and reuses Linux-generated LP64 bindings via `SkipBindingGeneration=true` because current ClangSharp runtimes do not support Intel macOS. The `generate-bindings` job produces them early with `HeaderOnly=true` (a metadata-only `cargo check` writes `c2pa.h`; it does not build the native library), so macOS does not wait for the rest of the matrix. Native macOS ARM64 tests (`arm64-native`) are manual opt-in (`test_macos_arm64`). `BuildArm64=true` builds both macOS architectures in one local build.
- Rust jobs cache the `c2pa-rs` workspace with `cache-workspaces: c2pa-rs`. Without it `Swatinem/rust-cache` looks for `Cargo.toml` at the repository root, finds none and caches only the cargo registry. Cache keys include `hashFiles('lib/Cargo.lock')` because `c2pa-rs` has no lockfile until the build copies one in.
- musl x64 cross-compilation is opt-in (`BuildLinuxMusl=true`, off locally/on in Ubuntu x64 CI). Install the pinned toolchain using `.github/scripts/install-musl-toolchain.sh` and the Rust musl target first. A separate Cargo invocation keeps musl flags out of host builds and binding generation; `--no-build` packaging requires the existing artifact. CI runs `tests/PackageSmoke` against the package in Alpine, fetching only its three c2pa-rs fixtures with `.github/scripts/fetch-smoke-fixtures.sh` instead of a full submodule checkout. musl ARM64 is deferred.

## Conventions

- **Namespace**: `ContentAuthenticity` for public API; `ContentAuthenticity.Bindings` for the internal generated P/Invoke layer. ClangSharp emits bindings as `internal`; native enums used in public signatures are listed as `PublicNativeEnum` items in `lib/ContentAuthenticity.csproj` and generated public in `ContentAuthenticity`
- **Native strings**: pass managed strings to native APIs with `Utils.ToUtf8CString` (NUL-terminated UTF-8), not `Encoding.UTF8.GetBytes`
- **Unsafe code**: All native interop uses `unsafe` blocks with pointer types; classes that own native handles implement `IDisposable`
- **File header**: `// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.`
- **Target framework**: .NET 10.0 only (`net10.0`)
- **Central package management**: Package versions are defined in `Directory.Packages.props`
- **Testing**: xUnit with Moq; test fixtures come from `c2pa-rs/sdk/tests/fixtures/`
- **Code style**: 4-space indent, LF line endings, file-scoped namespaces (see `.editorconfig`)
- **Do not hand-edit**: `lib/Bindings/*.cs` (generated by ClangSharp), `lib/Schema/*.cs` (generated by quicktype), or `lib/Cargo.lock` (generated by Cargo)
