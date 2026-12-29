// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using BenchmarkDotNet.Attributes;

namespace ContentAuthenticity.Benchmarks;

[BenchmarkCategory("Builder")]
public class BuilderBenchmarks
{
    private byte[] asset = [];
    private Context context = null!;
    private FixtureSigner signer = null!;

    [GlobalSetup]
    public void Setup()
    {
        asset = Fixtures.Read(Fixtures.UnsignedJpeg);
        context = new Context();
        signer = new FixtureSigner();

        using var signed = new MemoryStream();
        using (var builder = CreateBuilder())
            builder.Sign(new MemoryStream(asset, writable: false), signed, Fixtures.JpegFormat, signer);
        signed.Position = 0;
        using var reader = new Reader(context).WithStream(signed, Fixtures.JpegFormat);
        if (reader.Store.ActiveManifest is null)
            throw new InvalidOperationException("The signed benchmark asset must contain an active manifest.");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        signer.Dispose();
        context.Dispose();
    }

    [Benchmark]
    public long ToArchive()
    {
        using var builder = CreateBuilder();
        using var archive = new MemoryStream();
        builder.ToArchive(archive);
        return archive.Length;
    }

    [Benchmark]
    public long SignJpeg()
    {
        using var builder = CreateBuilder();
        using var source = new MemoryStream(asset, writable: false);
        using var signed = new MemoryStream();
        builder.Sign(source, signed, Fixtures.JpegFormat, signer);
        return signed.Length;
    }

    private Builder CreateBuilder() => new Builder(context).WithDefinition(Fixtures.ManifestDefinition);
}