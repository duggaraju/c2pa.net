// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using BenchmarkDotNet.Attributes;

namespace ContentAuthenticity.Benchmarks;

/// <summary>
/// Opens a new reader for each operation, so <see cref="ReadStore"/> measures first store access.
/// </summary>
[BenchmarkCategory("Reader")]
public class ReaderBenchmarks
{
    private byte[] asset = [];
    private Context context = null!;

    [Params(Fixtures.SignedJpeg, Fixtures.LargeManifestPng)]
    public string Asset { get; set; } = Fixtures.SignedJpeg;

    [GlobalSetup]
    public void Setup()
    {
        asset = Fixtures.Read(Asset);
        context = new Context();

        using var reader = Open();
        if (reader.Store.ActiveManifest is null)
            throw new InvalidOperationException($"{Asset} must contain an active manifest.");
    }

    [GlobalCleanup]
    public void Cleanup() => context.Dispose();

    [Benchmark]
    public string ReadJson()
    {
        using var reader = Open();
        return reader.Json;
    }

    [Benchmark]
    public ManifestStore ReadStore()
    {
        using var reader = Open();
        return reader.Store;
    }

    private Reader Open() => new Reader(context).WithStream(new MemoryStream(asset, writable: false), Asset.GetMimeType());
}