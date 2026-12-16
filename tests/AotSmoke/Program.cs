// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using ContentAuthenticity;
using ContentAuthenticity.Bindings;
using System.Security.Cryptography;
using System.Text.Json;
using ValidationState = ContentAuthenticity.Schema.Reader.ValidationStateEnum;

const string Title = "AOT smoke test";
const string CustomLabel = "org.example.smoke";

Console.WriteLine($"Native SDK: {C2pa.Version}");
var fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");

var settings = """{ "verify": { "verify_trust": false } }""".FromJson<Settings>();
using var contextBuilder = new ContextBuilder();
contextBuilder.SetSettings(settings);
using var context = contextBuilder.Build();

using var customData = JsonDocument.Parse("""{ "@context": "https://schema.org", "count": 3, "nested": { "ok": true } }""");
var definition = new ManifestDefinition
{
    Title = Title,
    ClaimGeneratorInfo = [new ClaimGeneratorInfo { Name = "AotSmoke", Version = "1.0" }],
    Assertions =
    [
        new ActionsAssertionV2(new ContentAuthenticity.Schema.ActionsAssertionV2
        {
            Actions =
            [
                new ContentAuthenticity.Schema.ActionItemV2
                {
                    Action = "c2pa.created",
                    DigitalSourceType = "http://cv.iptc.org/newscodes/digitalsourcetype/digitalCapture",
                },
            ],
        }),
        new CreativeWorkAssertion(new CreativeWorkAssertionData("https://schema.org", "CreativeWork")
        {
            Value = new Dictionary<string, object> { ["author"] = "AOT Smoke" },
        }),
        new CustomAssertion(CustomLabel, customData.RootElement),
    ],
};

using var builder = new Builder(context).WithDefinition(definition);
using var signer = new CallbackSigner(Path.Combine(fixtures, "rs256.pub"), Path.Combine(fixtures, "rs256.pem"));
using var source = File.OpenRead(Path.Combine(fixtures, "no_manifest.jpg"));
using var signed = new MemoryStream();
builder.Sign(source, signed, "image/jpeg", signer);
Check(signer.Calls > 0, "The managed signing callback was not invoked.");

signed.Position = 0;
using var reader = new Reader(context).WithStream(signed, "image/jpeg");
var store = reader.Store;
Check(store.ValidationState == ValidationState.Valid, $"Unexpected validation state {store.ValidationState}: {reader.Json}");
Check(store.ActiveManifest is not null && store.Manifests is not null, "No active manifest.");
var active = store.Manifests![store.ActiveManifest!];
Check(active.Title == Title, $"Unexpected title {active.Title}.");

var assertions = active.Assertions ?? [];
var labels = assertions.Select(a => a.Label).ToHashSet();
foreach (var label in new[] { "c2pa.actions.v2", "stds.schema-org.CreativeWork", CustomLabel })
    Check(labels.Contains(label), $"Missing assertion {label}: {string.Join(", ", labels)}");

var customElement = assertions.Single(a => a.Label == CustomLabel);
var custom = customElement.ToJson().FromJson<Assertion>();
Check(custom is CustomAssertion, $"Expected a CustomAssertion, got {custom.GetType().Name}.");
var data = (JsonElement)custom.Data;
Check(data.GetProperty("@context").GetString() == "https://schema.org", "Custom @context did not round-trip.");
Check(data.GetProperty("count").GetInt32() == 3 && data.GetProperty("nested").GetProperty("ok").GetBoolean(), "Custom data did not round-trip.");

var creativeWork = assertions.Single(a => a.Label == "stds.schema-org.CreativeWork").ToJson().FromJson<Assertion>();
Check(creativeWork is CreativeWorkAssertion, $"Expected a CreativeWorkAssertion, got {creativeWork.GetType().Name}.");

var roundTrip = store.ToJson().FromJson<ManifestStore>();
Check(roundTrip.ActiveManifest == store.ActiveManifest, "The manifest store did not round-trip.");

// Without reflection only library models and JSON value types have serialization metadata.
Check(Throws<NotSupportedException>(() => new UnregisteredData("x").ToJson()), "ToJson unexpectedly used reflection for an application type.");
Check(Throws<NotSupportedException>(() => new CustomAssertion(CustomLabel, new UnregisteredData("x"))), "CustomAssertion unexpectedly used reflection for application data.");

Console.WriteLine("Native loading, callback signing, read-back and assertion serialization passed.");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static bool Throws<TException>(Action action) where TException : Exception
{
    try
    {
        action();
        return false;
    }
    catch (TException)
    {
        return true;
    }
}

internal sealed record UnregisteredData(string Value);

internal sealed class CallbackSigner(string certPath, string keyPath) : ICallbackSigner, IDisposable
{
    private readonly RSA key = CreateKey(keyPath);

    public int Calls { get; private set; }

    public SigningAlg Alg => SigningAlg.Ps256;

    public string Certs { get; } = File.ReadAllText(certPath);

    public Uri? TimeAuthorityUrl => null;

    public int Sign(ReadOnlySpan<byte> data, Span<byte> signature)
    {
        Calls++;
        return key.SignData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    }

    public void Dispose() => key.Dispose();

    private static RSA CreateKey(string path)
    {
        var key = RSA.Create();
        key.ImportFromPem(File.ReadAllText(path));
        return key;
    }
}