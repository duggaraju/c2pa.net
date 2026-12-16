// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using ContentAuthenticity.Schema.Reader;
using System.Text.Json.Nodes;

namespace ContentAuthenticity.Tests;

public class VerificationTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, name);

    private static readonly Lazy<byte[]> SignedAsset = new(SignEs256);

    [Fact]
    public void Unsigned_ReportsUnsignedWithoutThrowing()
    {
        using var context = new Context();

        var result = Reader.Verify(context, Fixture("no_manifest.jpg"));

        Assert.Equal(VerificationStatus.Unsigned, result.Status);
        Assert.False(result.HasManifest);
        Assert.Equal(IntegrityStatus.NotChecked, result.Integrity);
        Assert.Equal(TrustStatus.NotChecked, result.Trust);
        Assert.Null(result.ActiveManifestLabel);
        Assert.Null(result.Store);
        Assert.Contains("no JUMBF data found", result.Message);
    }

    [Fact]
    public void ValidWithoutTrustAnchors_ReportsIntegrityButNotTrust()
    {
        using var context = new Context();

        var result = Verify(context, SignedAsset.Value);

        Assert.Equal(VerificationStatus.Valid, result.Status);
        Assert.Equal(IntegrityStatus.Valid, result.Integrity);
        Assert.Equal(TrustStatus.Untrusted, result.Trust);
        Assert.Contains(result.Failures, s => s.Code == "signingCredential.untrusted");
        Assert.Contains(result.Successes, s => s.Code == "claimSignature.validated");
        Assert.Equal("Verification test", result.ActiveManifest?.Title);
        Assert.True(result.IsEmbedded);
    }

    [Fact]
    public void TrustCheckDisabled_ReportsTrustNotChecked()
    {
        using var context = CreateContext(new JsonObject { ["verify"] = new JsonObject { ["verify_trust"] = false } });

        var result = Verify(context, SignedAsset.Value);

        Assert.Equal(VerificationStatus.Valid, result.Status);
        Assert.Equal(IntegrityStatus.Valid, result.Integrity);
        Assert.Equal(TrustStatus.NotChecked, result.Trust);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void TrustedAnchor_ReportsTrusted()
    {
        using var context = CreateTrustedContext();

        var result = Verify(context, SignedAsset.Value);

        Assert.Equal(VerificationStatus.Trusted, result.Status);
        Assert.Equal(IntegrityStatus.Valid, result.Integrity);
        Assert.Equal(TrustStatus.Trusted, result.Trust);
        Assert.Equal(ValidationState.Trusted, result.ValidationState);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void TamperedAsset_ReportsInvalidIntegrityIndependentlyOfTrust()
    {
        var tampered = (byte[])SignedAsset.Value.Clone();
        tampered[^200] ^= 0xFF;
        using var context = CreateTrustedContext();

        var result = Verify(context, tampered);

        Assert.Equal(VerificationStatus.Invalid, result.Status);
        Assert.Equal(IntegrityStatus.Invalid, result.Integrity);
        Assert.Equal(TrustStatus.Trusted, result.Trust);
        Assert.Contains(result.Failures, s => s.Code == "assertion.dataHash.mismatch");
    }

    [Fact]
    public void VerificationDisabled_ReportsNotVerifiedInsteadOfNativeInvalidState()
    {
        using var context = CreateContext(new JsonObject { ["verify"] = new JsonObject { ["verify_after_reading"] = false } });

        var result = Verify(context, SignedAsset.Value);

        Assert.Equal(VerificationStatus.NotVerified, result.Status);
        Assert.Equal(IntegrityStatus.NotChecked, result.Integrity);
        Assert.Equal(TrustStatus.NotChecked, result.Trust);
        Assert.True(result.HasManifest);
        Assert.Equal(ValidationState.Invalid, result.ValidationState);
    }

    [Fact]
    public void UnreadableAssets_ThrowInsteadOfReportingUnsigned()
    {
        using var context = new Context();

        var unsupported = Assert.Throws<C2paException>(() => Verify(context, new byte[100]));
        var truncated = Assert.Throws<C2paException>(() => Verify(context, SignedAsset.Value[..1000]));

        Assert.StartsWith("NotSupported", unsupported.Type);
        Assert.Contains("could not be parsed", truncated.Message);
        Assert.Throws<FileNotFoundException>(() => Reader.Verify(context, Fixture("does-not-exist.jpg")));
    }

    [Fact]
    public void RemoteManifestResolverFailure_ThrowsInsteadOfReportingUnsigned()
    {
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetHttpResolver(new FailingResolver());
        using var context = contextBuilder.Build();

        var exception = Assert.Throws<C2paException>(() => Reader.Verify(context, Fixture("cloud.jpg")));

        Assert.StartsWith("Remote", exception.Type);
    }

    [Fact]
    public void EmptyRemoteManifestResponse_ThrowsInsteadOfReportingUnsigned()
    {
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetHttpResolver(new EmptyResolver());
        using var context = contextBuilder.Build();

        var exception = Assert.Throws<C2paException>(() => Reader.Verify(context, Fixture("cloud.jpg")));

        Assert.StartsWith("Remote", exception.Type);
        Assert.Contains("empty", exception.Message);
    }

    [Fact]
    public void CawgIdentityResults_DoNotCountAsIntegrityCheck()
    {
        using var disabled = CreateContext(new JsonObject { ["verify"] = new JsonObject { ["verify_after_reading"] = false } });
        using var enabled = new Context();

        var notVerified = Reader.Verify(disabled, Fixture("C_with_CAWG_data.jpg"));
        var verified = Reader.Verify(enabled, Fixture("C_with_CAWG_data.jpg"));

        Assert.Contains(notVerified.Successes, s => s.Code?.StartsWith("cawg.") == true);
        Assert.Equal(VerificationStatus.NotVerified, notVerified.Status);
        Assert.Equal(IntegrityStatus.NotChecked, notVerified.Integrity);
        Assert.Equal(IntegrityStatus.Valid, verified.Integrity);
    }

    [Fact]
    public void GetVerificationResult_MatchesStaticVerify()
    {
        using var context = new Context();
        using var reader = new Reader(context);
        using var stream = new MemoryStream(SignedAsset.Value);
        reader.WithStream(stream, "image/jpeg");

        var result = reader.GetVerificationResult();

        Assert.Equal(VerificationStatus.Valid, result.Status);
        Assert.Equal(reader.Json, result.Json);
    }

    private static VerificationResult Verify(Context context, byte[] asset)
    {
        using var stream = new MemoryStream(asset);
        return Reader.Verify(context, stream, "image/jpeg");
    }

    private static Context CreateTrustedContext()
    {
        var anchors = File.ReadAllText(Fixture(Path.Combine("certs", "trust", "test_cert_root_bundle.pem")));
        return CreateContext(new JsonObject
        {
            ["verify"] = new JsonObject { ["verify_trust"] = true },
            ["trust"] = new JsonObject { ["trust_anchors"] = anchors },
        });
    }

    private static Context CreateContext(JsonObject settings)
    {
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetSettings(settings.ToJsonString());
        return contextBuilder.Build();
    }

    private static byte[] SignEs256()
    {
        using var context = new Context();
        using var builder = new Builder(context).WithDefinition(new ManifestDefinition
        {
            Title = "Verification test",
            Format = "image/jpeg",
            ClaimGeneratorInfo = [new ClaimGeneratorInfo { Name = "c2pa.net tests" }],
        });
        builder.SetIntent(C2paBuilderIntent.Create, C2paDigitalSourceType.DigitalCapture);
        using var source = File.OpenRead(Fixture("no_manifest.jpg"));
        using var output = new MemoryStream();
        builder.Sign(source, output, "image/jpeg", new SignerInfo(
            SigningAlg.Es256,
            File.ReadAllText(Fixture(Path.Combine("certs", "es256.pub"))),
            File.ReadAllText(Fixture(Path.Combine("certs", "es256.pem")))));
        return output.ToArray();
    }

    private sealed class FailingResolver : IHttpResolver
    {
        public HttpResolverResponse Resolve(HttpResolverRequest request, CancellationToken cancellationToken) =>
            throw new HttpRequestException($"Network access is disabled in tests: {request.Url}");
    }

    private sealed class EmptyResolver : IHttpResolver
    {
        public HttpResolverResponse Resolve(HttpResolverRequest request, CancellationToken cancellationToken) => new() { Status = 200 };
    }
}