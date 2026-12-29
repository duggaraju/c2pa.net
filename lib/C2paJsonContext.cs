// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace ContentAuthenticity;

/// <summary>
/// Source-generated metadata for every model the library serializes, so trimmed and NativeAOT
/// applications do not need reflection-based serialization. The generated schemas reuse type
/// names across namespaces, so each schema gets its own context.
/// </summary>
internal static class C2paJsonContext
{
    public static IJsonTypeInfoResolver Resolver { get; } = JsonTypeInfoResolver.Combine(
        C2paBuilderJsonContext.Default,
        C2paReaderJsonContext.Default,
        C2paSettingsJsonContext.Default,
        C2paAssertionJsonContext.Default,
        C2paValueJsonContext.Default);
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ManifestDefinition))]
[JsonSerializable(typeof(ClaimGeneratorInfo))]
[JsonSerializable(typeof(Ingredient))]
[JsonSerializable(typeof(Schema.Builder.ManifestDefinition), TypeInfoPropertyName = "SchemaManifestDefinition")]
[JsonSerializable(typeof(Schema.Builder.ClaimGeneratorInfo), TypeInfoPropertyName = "SchemaClaimGeneratorInfo")]
[JsonSerializable(typeof(Schema.Builder.Ingredient), TypeInfoPropertyName = "SchemaIngredient")]
internal sealed partial class C2paBuilderJsonContext : JsonSerializerContext
{
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ManifestStore))]
[JsonSerializable(typeof(Schema.Reader.Reader), TypeInfoPropertyName = "SchemaReader")]
internal sealed partial class C2paReaderJsonContext : JsonSerializerContext
{
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(Schema.Settings.Settings), TypeInfoPropertyName = "SchemaSettings")]
internal sealed partial class C2paSettingsJsonContext : JsonSerializerContext
{
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Schema.C2PaStandardAssertionsSchema))]
[JsonSerializable(typeof(Schema.ActionItemV2))]
[JsonSerializable(typeof(Schema.ActionsAssertionV2), TypeInfoPropertyName = "SchemaActionsAssertionV2")]
[JsonSerializable(typeof(Schema.SoftBindingAssertion), TypeInfoPropertyName = "SchemaSoftBindingAssertion")]
[JsonSerializable(typeof(Schema.CertificateStatusAssertion), TypeInfoPropertyName = "SchemaCertificateStatusAssertion")]
[JsonSerializable(typeof(Schema.AssetReferenceAssertion), TypeInfoPropertyName = "SchemaAssetReferenceAssertion")]
[JsonSerializable(typeof(Schema.AssetTypeAssertion), TypeInfoPropertyName = "SchemaAssetTypeAssertion")]
[JsonSerializable(typeof(Assertion))]
[JsonSerializable(typeof(ClaimThumbnailAssertion))]
[JsonSerializable(typeof(IngredientThumbnailAssertion))]
[JsonSerializable(typeof(ActionsAssertion))]
[JsonSerializable(typeof(ActionsAssertionV2))]
[JsonSerializable(typeof(CustomAssertion))]
[JsonSerializable(typeof(SchemaDotOrg))]
[JsonSerializable(typeof(CreativeWorkAssertion))]
[JsonSerializable(typeof(EmbeddedDataAssertion))]
[JsonSerializable(typeof(MetadataAssertion))]
[JsonSerializable(typeof(SoftBindingAssertion))]
[JsonSerializable(typeof(CertificateStatusAssertion))]
[JsonSerializable(typeof(TimeStampAssertion))]
[JsonSerializable(typeof(AssetReferenceAssertion))]
[JsonSerializable(typeof(AssetTypeAssertion))]
internal sealed partial class C2paAssertionJsonContext : JsonSerializerContext
{
}

// Runtime types commonly stored in object-typed model values, such as assertion data and extension data.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(decimal))]
[JsonSerializable(typeof(DateTime))]
[JsonSerializable(typeof(DateTimeOffset))]
[JsonSerializable(typeof(Guid))]
[JsonSerializable(typeof(Uri))]
[JsonSerializable(typeof(byte[]))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(object[]))]
[JsonSerializable(typeof(List<object>))]
[JsonSerializable(typeof(Dictionary<string, object>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(JsonDocument))]
[JsonSerializable(typeof(JsonNode))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(JsonArray))]
[JsonSerializable(typeof(JsonValue))]
internal sealed partial class C2paValueJsonContext : JsonSerializerContext
{
}