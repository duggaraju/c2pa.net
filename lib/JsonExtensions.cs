// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization.Metadata;

namespace ContentAuthenticity;

public static class JsonExtensions
{
    public class AssertionTypeConverter : JsonConverter<Assertion>
    {
        public override Assertion? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using JsonDocument doc = JsonDocument.ParseValue(ref reader);
            JsonElement root = doc.RootElement;
            string? label = root.GetProperty("label").GetString() ?? throw new JsonException("Missing label property");
            Type assertionType = GetAssertionTypeFromLabel(label);
            return doc.Deserialize(options.GetTypeInfo(assertionType)) as Assertion;
        }

        public override void Write(Utf8JsonWriter writer, Assertion value, JsonSerializerOptions options)
        {
            JsonSerializer.Serialize(writer, value, options.GetTypeInfo(value.GetType()));
        }

        private static Type GetAssertionTypeFromLabel(string label)
        {
            return JsonExtensions.GetAssertionTypeFromLabel(label) ?? throw new JsonException();
        }
    }

    /// <summary>
    /// Resolves the library's source-generated metadata. Other types fall back to
    /// reflection-based metadata only where reflection-based serialization is enabled,
    /// which trimmed and NativeAOT applications disable by default.
    /// </summary>
    internal static IJsonTypeInfoResolver TypeInfoResolver { get; } = CreateTypeInfoResolver();

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The reflection resolver is only created when JsonSerializer.IsReflectionEnabledByDefault is true. Trimmed and NativeAOT apps default that feature switch to false, which removes this branch.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The reflection resolver is only created when JsonSerializer.IsReflectionEnabledByDefault is true. Trimmed and NativeAOT apps default that feature switch to false, which removes this branch.")]
    private static IJsonTypeInfoResolver CreateTypeInfoResolver()
    {
        return JsonSerializer.IsReflectionEnabledByDefault
            ? JsonTypeInfoResolver.Combine(C2paJsonContext.Resolver, new DefaultJsonTypeInfoResolver())
            : C2paJsonContext.Resolver;
    }

    /// <summary>
    /// Creates the options used to serialize the library's models. In trimmed and NativeAOT
    /// applications only ContentAuthenticity model types and common JSON value types are supported.
    /// </summary>
    public static JsonSerializerOptions JsonSerializerOptions(bool indented = true)
    {
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = TypeInfoResolver,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = indented,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NewLine = "\n"
        };

        options.Converters.Add(new AssertionTypeConverter());
        AddConverters(options, Schema.Builder.Converter.Settings);
        AddConverters(options, Schema.Reader.Converter.Settings);
        AddConverters(options, Schema.Settings.Converter.Settings);
        AddReflectionEnumConverter(options);
        return options;
    }

    // Keeps enums in application types serialized as strings where reflection-based serialization is available.
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The converter is only added when JsonSerializer.IsReflectionEnabledByDefault is true. Trimmed and NativeAOT apps default that feature switch to false, which removes this branch.")]
    private static void AddReflectionEnumConverter(JsonSerializerOptions options)
    {
        if (JsonSerializer.IsReflectionEnabledByDefault)
            options.Converters.Add(new JsonStringEnumConverter());
    }

    private static void AddConverters(JsonSerializerOptions options, JsonSerializerOptions generatedOptions)
    {
        foreach (var converter in generatedOptions.Converters)
            options.Converters.Add(converter);
    }

    /// <summary>Deserializes <paramref name="json"/> with <see cref="JsonSerializerOptions(bool)"/>.</summary>
    /// <exception cref="NotSupportedException">
    /// <typeparamref name="T"/> is not a library model type and reflection-based serialization is disabled.
    /// </exception>
    public static T FromJson<T>(this string json)
    {
        return JsonSerializer.Deserialize(json, JsonTypeInfoSerializer.GetTypeInfo<T>(JsonSerializerOptions())) ?? throw new JsonException("Failed to deserialize JSON.");
    }

    public static Type GetAssertionTypeFromLabel(string label)
    {
        return label switch
        {
            "c2pa.actions" => typeof(ActionsAssertion),
            "c2pa.actions.v2" => typeof(ActionsAssertionV2),
            "c2pa.soft-binding" => typeof(SoftBindingAssertion),
            "c2pa.asset-type" => typeof(AssetTypeAssertion),
            "c2pa.asset-ref" => typeof(AssetReferenceAssertion),
            "c2pa.time-stamp" => typeof(TimeStampAssertion),
            "c2pa.certificate-status" => typeof(CertificateStatusAssertion),
            "c2pa.embedded-data" => typeof(EmbeddedDataAssertion),
            "c2pa.metadata" => typeof(MetadataAssertion),
            "stds.schema-org.CreativeWork" => typeof(CreativeWorkAssertion),
            string s when s.StartsWith("c2pa.thumbnail.claim") => typeof(ClaimThumbnailAssertion),
            string s when s.StartsWith("c2pa.thumbnail.ingredient") => typeof(IngredientThumbnailAssertion),
            _ => typeof(CustomAssertion),
        };
    }

    /// <summary>Serializes <paramref name="obj"/> with <see cref="JsonSerializerOptions(bool)"/>.</summary>
    /// <exception cref="NotSupportedException">
    /// <typeparamref name="T"/> is not a library model type and reflection-based serialization is disabled.
    /// </exception>
    public static string ToJson<T>(this T obj, bool indented = true) => JsonSerializer.Serialize(obj, JsonTypeInfoSerializer.GetTypeInfo<T>(JsonSerializerOptions(indented)));
}