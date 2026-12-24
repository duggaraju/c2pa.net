// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Text.Json.Serialization.Metadata;

namespace ContentAuthenticity;

/// <summary>
/// Serializes values through the metadata configured on the options instead of the
/// reflection-based <see cref="JsonSerializer"/> overloads. Used by the generated schema converters.
/// </summary>
internal static class JsonTypeInfoSerializer
{
    public static void Serialize<T>(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, GetTypeInfo<T>(options));

    public static T? Deserialize<T>(ref Utf8JsonReader reader, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize(ref reader, GetTypeInfo<T>(options));

    public static JsonTypeInfo<T> GetTypeInfo<T>(JsonSerializerOptions options) =>
        (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
}