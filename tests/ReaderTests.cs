// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity.Tests;

using System.Text.Json.Nodes;
using ValidationState = ContentAuthenticity.Schema.Reader.ValidationState;

public class ReaderTests
{
    // Fixtures from c2pa-rs/sdk/tests/fixtures that embed a manifest and read without network access.
    public static TheoryData<string> SignedFixtures =>
    [
        "adobe-20220124-E-clm-CAICAI.jpg",
        "boxhash.jpg",
        "C.jpg",
        "C_with_CAWG_data.jpg",
        "CA.jpg",
        "CA_ct.jpg",
        "CACA.jpg",
        "CACAE-uri-CA.jpg",
        "CIE-sig-CA.jpg",
        "dashinit.mp4",
        "E-sig-CA.jpg",
        "exp-test1.png",
        "express-signed.pdf",
        "legacy.mp4",
        "legacy_ingredient_hash.jpg",
        "ocsp.jpg",
        "ocsp_with_assertion.jpg",
        "polyglot_signed.jpg",
        "update_manifest.jpg",
        "video1.mp4",
        "XCA.jpg",
    ];

    [Fact]
    public void WithStream_UnsignedAsset_ConsumesReader()
    {
        using var asset = File.OpenRead(Fixture("no_manifest.jpg"));
        using var context = new Context();
        var reader = new Reader(context);

        var error = Assert.Throws<C2paException>(() => reader.WithStream(asset, "image/jpeg"));

        Assert.StartsWith("ManifestNotFound:", error.Message);
        Assert.True(reader.IsDisposed);
        reader.Dispose();
    }

    [Fact]
    public void WithFragment_InvalidFragment_ConsumesReader()
    {
        using var asset = new MemoryStream();
        using var fragment = new MemoryStream();
        var reader = new Reader();

        Assert.Throws<C2paException>(() => reader.WithFragment(asset, fragment, "video/mp4"));

        Assert.True(reader.IsDisposed);
        reader.Dispose();
    }

    [Fact]
    public void WithStreamAndManifest_InvalidManifest_ConsumesReader()
    {
        using var asset = File.OpenRead(Fixture("no_manifest.jpg"));
        var reader = new Reader();

        Assert.Throws<C2paException>(() => reader.WithStreamAndManifest(asset, "image/jpeg", [1]));

        Assert.True(reader.IsDisposed);
        reader.Dispose();
    }

    [Fact]
    public void WithFile_SignedJpeg_ReadsTheActiveManifest()
    {
        using var context = OfflineContext();
        using var reader = new Reader(context).WithFile(Fixture("C.jpg"));
        var store = reader.Store;

        Assert.True(reader.IsEmbedded);
        Assert.Null(reader.RemoteUrl);
        Assert.Equal("contentauth:urn:uuid:b2b1f7fa-b119-4de1-9c0d-c97fbea3f2c3", store.ActiveManifest);
        Assert.Equal(ValidationState.Valid, store.ValidationState);
        Assert.Equal(["signingCredential.untrusted"], store.ValidationStatus!.Select(status => status.Code));

        var manifest = Assert.Single(store.Manifests!).Value;
        Assert.Equal(store.ActiveManifest, manifest.Label);
        Assert.Equal("C.jpg", manifest.Title);
        Assert.Equal("image/jpeg", manifest.Format);
        Assert.Equal("xmp:iid:22704d84-c37f-4733-a207-56c4c2e67b1a", manifest.InstanceId);
        Assert.Equal(["make_test_images/0.33.1", "c2pa-rs/0.33.1"], manifest.ClaimGeneratorInfo!.Select(info => $"{info.Name}/{info.Version}"));
        Assert.Equal(["stds.schema-org.CreativeWork", "c2pa.actions.v2"], manifest.Assertions!.Select(assertion => assertion.Label));
        Assert.Equal(Schema.Reader.SigningAlgSchema.Ps256, manifest.SignatureInfo!.Alg);
        Assert.Equal("C2PA Test Signing Cert", manifest.SignatureInfo.Issuer);
        Assert.Equal("2024-08-06T21:53:37+00:00", manifest.SignatureInfo.Time);
    }

    [Theory]
    [InlineData("CACAE-uri-CA.jpg", "contentauth:urn:uuid:a335af65-30be-42be-95a7-ac576ff692cc", "CACAE-uri-CA.jpg", "image/jpeg", "C2PA Test Signing Cert", 3)]
    [InlineData("express-signed.pdf", "urn:uuid:e387e6cb-4b85-4c4b-a4cb-043922ebcb55", "Generated PDF: Untitled - December 12, 2023 at 11.19.22", "application/pdf", "Adobe Inc.", 2)]
    [InlineData("video1.mp4", "urn:uuid:8da8ffb6-3de4-430a-8924-5b58b561e647", "My Title", "video/mp4", "C2PA Test Signing Cert", 2)]
    public void WithFile_SignedFixture_ReadsTheActiveManifest(string fixture, string label, string title, string format, string issuer, int manifestCount)
    {
        using var context = OfflineContext();
        using var reader = new Reader(context).WithFile(Fixture(fixture));
        var store = reader.Store;

        Assert.True(reader.IsEmbedded);
        Assert.Equal(label, store.ActiveManifest);
        Assert.Equal(ValidationState.Valid, store.ValidationState);
        Assert.Equal(manifestCount, store.Manifests!.Count);

        var manifest = store.Manifests[label];
        Assert.Equal(label, manifest.Label);
        Assert.Equal(title, manifest.Title);
        Assert.Equal(format, manifest.Format);
        Assert.Equal(issuer, manifest.SignatureInfo?.Issuer);
    }

    [Fact]
    public void WithStream_ReadsTheSameManifestStoreAsWithFile()
    {
        using var context = OfflineContext();
        using var fileReader = new Reader(context).WithFile(Fixture("C.jpg"));
        using var asset = File.OpenRead(Fixture("C.jpg"));
        using var streamReader = new Reader(context).WithStream(asset, "image/jpeg");

        Assert.Equal("contentauth:urn:uuid:b2b1f7fa-b119-4de1-9c0d-c97fbea3f2c3", streamReader.Store.ActiveManifest);
        AssertJsonEquivalent(fileReader.Json, streamReader.Json);
    }

    [Theory]
    [InlineData("XCA.jpg", "assertion.dataHash.mismatch")]
    [InlineData("E-sig-CA.jpg", "claimSignature.mismatch")]
    [InlineData("dashinit.mp4", "assertion.bmffHash.mismatch")]
    public void WithFile_TamperedFixture_ReportsInvalidState(string fixture, string failureCode)
    {
        using var context = OfflineContext();
        using var reader = new Reader(context).WithFile(Fixture(fixture));
        var store = reader.Store;

        Assert.Equal(ValidationState.Invalid, store.ValidationState);
        Assert.Contains(failureCode, store.ValidationStatus!.Select(status => status.Code));
    }

    [Theory]
    [InlineData("no_manifest.jpg")]
    [InlineData("sample1.png")]
    [InlineData("video1_no_manifest.mp4")]
    public void WithFile_UnsignedFixture_ThrowsManifestNotFound(string fixture)
    {
        AssertReadFails(Fixture(fixture), "ManifestNotFound: no JUMBF data found");
    }

    [Theory]
    [InlineData("sample3.invalid.wav", "Other: asset could not be parsed: Invalid RIFF format")]
    [InlineData("no_alg.jpg", "Other: unknown algorithm")]
    [InlineData("unsupported_type.txt", "NotSupported: type is unsupported")]
    public void WithFile_MalformedFixture_Throws(string fixture, string expectedError)
    {
        AssertReadFails(Fixture(fixture), expectedError);
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3, 4, 5 }, "NotSupported: type is unsupported")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 0x00 }, "Other: asset could not be parsed: Could not parse input JPEG")]
    public void WithStream_MalformedJpeg_ThrowsAndConsumesReader(byte[] bytes, string expectedError)
    {
        using var context = OfflineContext();
        using var asset = new MemoryStream(bytes);
        var reader = new Reader(context);

        var error = Assert.Throws<C2paException>(() => reader.WithStream(asset, "image/jpeg"));

        Assert.Equal(expectedError, error.Message);
        Assert.True(reader.IsDisposed);
    }

    [Fact]
    public void WithFile_RemoteManifestWhileOffline_ThrowsWithoutFetching()
    {
        AssertReadFails(
            Fixture("cloud.jpg"),
            "Remote: must fetch remote manifests from url https://cai-manifests.adobe.com/manifests/adobe-urn-uuid-5f37e182-3687-462e-a7fb-573462780391");
    }

    [Fact]
    public void FromFile_WithNonExistentFile_ShouldThrowException()
    {
        // Arrange
        var nonExistentFile = Path.Combine(Path.GetTempPath(), "non-existent-file.jpg");

        // Act & Assert
        Assert.Throws<FileNotFoundException>(() =>
        {
            using var ctx = new Context();
            using var reader = new Reader(ctx).WithFile(nonExistentFile);
        });
    }

    [Theory]
    [MemberData(nameof(SignedFixtures))]
    public void Store_RoundTripsTheReaderJson(string fixture)
    {
        using var context = OfflineContext();
        using var reader = new Reader(context).WithFile(Fixture(fixture));
        var json = reader.Json;
        var store = reader.Store;

        Assert.NotNull(store.ActiveManifest);
        Assert.Contains(store.ActiveManifest, store.Manifests!.Keys);
        AssertJsonEquivalent(json, store.ToJson());
    }

    [Theory]
    [MemberData(nameof(SignedFixtures))]
    public void CrJson_IsParseableAndListsEveryManifest(string fixture)
    {
        using var context = OfflineContext();
        using var reader = new Reader(context).WithFile(Fixture(fixture));

        var crJson = Assert.IsType<JsonObject>(JsonNode.Parse(reader.CrJson));

        Assert.Equal("https://c2pa.org/crjson", (string?)crJson["@context"]?["@vocab"]);
        var labels = crJson["manifests"]!.AsArray().Select(manifest => (string?)manifest?["label"]);
        Assert.Equal(reader.Store.Manifests!.Keys.Order(), labels.Order());
    }

    private static string Fixture(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, name);
        Assert.True(File.Exists(path), $"Test fixture {name} is missing from {AppContext.BaseDirectory}.");
        return path;
    }

    // Keeps the reader tests off the network: remote manifests aren't fetched and native requests are blocked.
    private static Context OfflineContext()
    {
        using var builder = new ContextBuilder();
        builder.SetSettings("""{"verify":{"remote_manifest_fetch":false},"core":{"allowed_network_hosts":[]}}""");
        return builder.Build();
    }

    private static void AssertReadFails(string path, string expectedError)
    {
        using var context = OfflineContext();
        var reader = new Reader(context);

        var error = Assert.Throws<C2paException>(() => reader.WithFile(path));

        Assert.Equal(expectedError, error.Message);
        Assert.True(reader.IsDisposed);
    }

    private static void AssertJsonEquivalent(string expectedJson, string actualJson)
    {
        var expectedNode = JsonNode.Parse(expectedJson);
        var actualNode = JsonNode.Parse(actualJson);
        Assert.True(
            JsonNode.DeepEquals(expectedNode, actualNode),
            $"JSON documents are not equivalent.\nExpected: {expectedJson}\nActual: {actualJson}");
    }
}