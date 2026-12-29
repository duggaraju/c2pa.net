#!/usr/bin/env bash
set -euo pipefail

# tests/PackageSmoke needs three files from the c2pa-rs submodule. Fetching only those blobs at the
# pinned commit avoids cloning the whole submodule when the job only packages and tests a prebuilt library.
sha="$(git rev-parse HEAD:c2pa-rs)"
url="$(git config --file .gitmodules submodule.c2pa-rs.url)"

mkdir -p c2pa-rs
git -C c2pa-rs init --quiet
git -C c2pa-rs remote add origin "$url"
git -C c2pa-rs sparse-checkout set --no-cone \
    /sdk/tests/fixtures/no_manifest.jpg \
    /sdk/tests/fixtures/certs/rs256.pub \
    /sdk/tests/fixtures/certs/rs256.pem
git -C c2pa-rs fetch --quiet --depth 1 --filter=blob:none origin "$sha"
git -C c2pa-rs checkout --quiet FETCH_HEAD

for file in no_manifest.jpg certs/rs256.pub certs/rs256.pem; do
    test -s "c2pa-rs/sdk/tests/fixtures/$file"
done
