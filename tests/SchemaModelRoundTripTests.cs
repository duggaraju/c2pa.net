// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Text.Json.Nodes;

namespace ContentAuthenticity.Tests;

public class SchemaModelRoundTripTests
{
    [Theory]
    [InlineData(typeof(ManifestDefinition), """
        {
            "title": "Test image",
            "format": "image/jpeg",
            "vendor": "org.example",
            "assertions": [
                {
                    "label": "org.example.test",
                    "kind": "Json",
                    "data": { "value": 42, "items": [1, "two", null, { "nested": true }] }
                }
            ]
        }
        """)]
    [InlineData(typeof(ManifestStore), """
        {
            "active_manifest": "org.example:urn:uuid:test",
            "manifests": {
                "org.example:urn:uuid:test": {
                    "title": "Test image",
                    "format": "image/jpeg",
                    "label": "org.example:urn:uuid:test",
                    "claim_version": 2,
                    "claim_generator_info": [
                        { "name": "array hash", "icon": { "format": "image/png", "identifier": "a.png", "hash": [1, 2, 3] } },
                        { "name": "string hash", "icon": { "format": "image/png", "identifier": "b.png", "hash": "AQID" } }
                    ]
                }
            },
            "validation_state": "Valid"
        }
        """)]
    [InlineData(typeof(Settings), """
        {
            "core": {},
            "verify": {
                "verify_after_reading": true,
                "remote_manifest_fetch": false
            }
        }
        """)]
    [InlineData(typeof(Settings), """
        { "builder": { "bmff_hash_exclude_free_and_skip_boxes": false, "ignore_ingredient_errors": false, "prefer_box_hash": false, "intent": "edit" } }
        """)]
    [InlineData(typeof(Settings), """
        { "builder": { "bmff_hash_exclude_free_and_skip_boxes": false, "ignore_ingredient_errors": false, "prefer_box_hash": false, "intent": { "create": "http://cv.iptc.org/newscodes/digitalsourcetype/digitalCapture" } } }
        """)]
    [InlineData(typeof(Assertion), """
        { "label": "stds.schema-org.CreativeWork", "data": { "@context": "https://schema.org", "@type": "CreativeWork", "author": "Jane" } }
        """)]
    [InlineData(typeof(Assertion), """
        { "label": "org.example.custom", "data": { "@context": "https://schema.org", "count": 3 } }
        """)]
    public void GeneratedModel_ShouldRoundTripJson(Type modelType, string json)
    {
        AssertRoundTrip(modelType, json, JsonExtensions.JsonSerializerOptions(indented: false));
        AssertRoundTrip(modelType, json, CreateSourceGeneratedOnlyOptions());
    }

    public static TheoryData<Type> AssertionTypes() =>
        new(typeof(Assertion).Assembly.GetTypes().Where(type => type.IsAssignableTo(typeof(Assertion)) && !type.ContainsGenericParameters));

    [Theory]
    [MemberData(nameof(AssertionTypes))]
    public void AssertionType_ShouldHaveSourceGeneratedMetadata(Type assertionType)
    {
        var options = CreateSourceGeneratedOnlyOptions();

        Assert.NotNull(options.TypeInfoResolver!.GetTypeInfo(assertionType, options));
    }

    // Trimmed and NativeAOT applications disable reflection, leaving only the library's source-generated metadata.
    private static JsonSerializerOptions CreateSourceGeneratedOnlyOptions()
    {
        var options = JsonExtensions.JsonSerializerOptions(indented: false);
        options.TypeInfoResolver = C2paJsonContext.Resolver;
        return options;
    }

    private static void AssertRoundTrip(Type modelType, string json, JsonSerializerOptions options)
    {
        var model = JsonSerializer.Deserialize(json, modelType, options);
        var roundTrippedJson = JsonSerializer.Serialize(model, modelType, options);

        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(roundTrippedJson)),
            $"JSON documents are not equivalent.\nExpected: {json}\nActual: {roundTrippedJson}");
    }
}