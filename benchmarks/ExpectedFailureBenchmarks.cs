// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using BenchmarkDotNet.Attributes;

namespace ContentAuthenticity.Benchmarks;

/// <summary>
/// Measures intentional error paths. Any outcome other than the expected native error fails the benchmark.
/// </summary>
[BenchmarkCategory("ExpectedFailure")]
[ExceptionDiagnoser]
public class ExpectedFailureBenchmarks
{
    private byte[] asset = [];
    private Context context = null!;

    [GlobalSetup]
    public void Setup()
    {
        asset = Fixtures.Read(Fixtures.UnsignedJpeg);
        context = new Context();
        _ = ReadUnsignedAsset();
    }

    [GlobalCleanup]
    public void Cleanup() => context.Dispose();

    [Benchmark]
    public C2paException ReadUnsignedAsset()
    {
        try
        {
            using var reader = new Reader(context).WithStream(new MemoryStream(asset, writable: false), Fixtures.JpegFormat);
        }
        catch (C2paException error) when (error.Message.StartsWith("ManifestNotFound", StringComparison.Ordinal))
        {
            return error;
        }

        throw new InvalidOperationException($"Reading {Fixtures.UnsignedJpeg} must fail with ManifestNotFound.");
    }
}