// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using BenchmarkDotNet.Attributes;
using System.Text.Json.Nodes;

namespace ContentAuthenticity.Benchmarks;

/// <summary>
/// Measures repeated access on one open reader and manifest store serialization without native reads.
/// </summary>
[BenchmarkCategory("ManifestStore")]
public class ManifestStoreBenchmarks
{
    private Context context = null!;
    private Reader reader = null!;
    private string json = "";
    private ManifestStore store = null!;

    [Params(Fixtures.SignedJpeg, Fixtures.LargeManifestPng)]
    public string Asset { get; set; } = Fixtures.SignedJpeg;

    [GlobalSetup]
    public void Setup()
    {
        context = new Context();
        reader = new Reader(context).WithStream(new MemoryStream(Fixtures.Read(Asset), writable: false), Asset.GetMimeType());
        json = reader.Json;
        store = json.FromJson<ManifestStore>();
        if (store.ActiveManifest is null)
            throw new InvalidOperationException($"{Asset} must contain an active manifest.");
        if (!JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(store.ToJson())))
            throw new InvalidOperationException($"The {Asset} manifest store must round-trip without changes.");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        reader.Dispose();
        context.Dispose();
    }

    [Benchmark]
    public string RepeatedJson() => reader.Json;

    [Benchmark]
    public ManifestStore RepeatedStore() => reader.Store;

    [Benchmark]
    public ManifestStore Deserialize() => json.FromJson<ManifestStore>();

    [Benchmark]
    public string Serialize() => store.ToJson();

    [Benchmark]
    public string RoundTrip() => json.FromJson<ManifestStore>().ToJson();
}