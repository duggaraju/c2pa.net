// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using ContentAuthenticity.Bindings;
using System.Security.Cryptography;

namespace ContentAuthenticity.Benchmarks;

internal static class Fixtures
{
    public const string JpegFormat = "image/jpeg";

    // C.jpg has one manifest (about 5 KB of JSON); exp-test1.png has six (about 94 KB).
    public const string SignedJpeg = "C.jpg";

    public const string LargeManifestPng = "exp-test1.png";

    public const string UnsignedJpeg = "no_manifest.jpg";

    public const string ManifestDefinition = """
        {
            "claim_generator_info": [
                {
                    "name": "ContentAuthenticity.Benchmarks",
                    "version": "1.0"
                }
            ],
            "title": "benchmark.jpg",
            "assertions": [
                {
                    "label": "c2pa.actions",
                    "data": {
                        "actions": [
                            {
                                "action": "c2pa.created",
                                "digitalSourceType": "http://cv.iptc.org/newscodes/digitalsourcetype/digitalCapture"
                            }
                        ]
                    }
                }
            ]
        }
        """;

    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    public static byte[] Read(string name) => File.ReadAllBytes(PathOf(name));
}

internal sealed class FixtureSigner : ICallbackSigner, IDisposable
{
    private readonly RSA key = RSA.Create();

    public FixtureSigner()
    {
        key.ImportFromPem(File.ReadAllText(Fixtures.PathOf("certs/rs256.pem")));
        Certs = File.ReadAllText(Fixtures.PathOf("certs/rs256.pub"));
    }

    public SigningAlg Alg => SigningAlg.Ps256;

    public string Certs { get; }

    public Uri? TimeAuthorityUrl => null;

    public int Sign(ReadOnlySpan<byte> data, Span<byte> signature) =>
        key.SignData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    public void Dispose() => key.Dispose();
}