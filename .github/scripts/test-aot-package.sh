#!/bin/sh
set -eu

version="${1:?Pass the locally built NuGet package version}"
runtime="${2:-linux-x64}"
project=tests/AotSmoke/AotSmoke.csproj
config=tests/AotSmoke/NuGet.Config
output=/tmp/c2pa-aot-smoke
export NUGET_PACKAGES="$output/packages"

# Re-packing the same version must not reuse a previously extracted copy.
rm -rf "$NUGET_PACKAGES/contentauthenticity"

# Publish restores the ILLink and ILCompiler packs, so these steps must not pass --no-restore.
# AotSmoke treats every trim and AOT analysis warning as an error.
for mode in PublishTrimmed PublishAot; do
    rm -rf tests/AotSmoke/bin tests/AotSmoke/obj
    dotnet publish "$project" --configfile "$config" --configuration Release --runtime "$runtime" \
        -p:"$mode"=true -p:ContentAuthenticityPackageVersion="$version" --output "$output/$mode"
    test -f "$output/$mode/libc2pa_c.so"
    "$output/$mode/AotSmoke"
done
