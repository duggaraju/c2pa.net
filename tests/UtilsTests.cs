// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity.Tests;

public class UtilsTests
{
    [Theory]
    [InlineData(".jpg", "image/jpeg")]
    [InlineData(".jpeg", "image/jpeg")]
    [InlineData(".png", "image/png")]
    [InlineData(".webp", "image/webp")]
    [InlineData(".tiff", "image/tiff")]
    [InlineData(".tif", "image/tiff")]
    [InlineData(".pdf", "application/pdf")]
    [InlineData(".mp4", "video/mp4")]
    [InlineData(".mov", "video/quicktime")]
    [InlineData(".avi", "video/x-msvideo")]
    [InlineData(".mp3", "audio/mpeg")]
    [InlineData(".wav", "audio/wav")]
    [InlineData(".unknown", "application/octet-stream")]
    public void GetMimeTypeFromExtension_ShouldReturnCorrectMimeType(string extension, string expectedMimeType)
    {
        // Act
        var mimeType = Utils.GetMimeTypeFromExtension(extension);

        // Assert
        Assert.Equal(expectedMimeType, mimeType);
    }

    [Theory]
    [InlineData(".JPG", "image/jpeg")]
    [InlineData(".PNG", "image/png")]
    [InlineData(".WEBP", "image/webp")]
    public void GetMimeTypeFromExtension_ShouldBeCaseInsensitive(string extension, string expectedMimeType)
    {
        // Act
        var mimeType = Utils.GetMimeTypeFromExtension(extension);

        // Assert
        Assert.Equal(expectedMimeType, mimeType);
    }

    [Theory]
    [InlineData("c2pa.actions", typeof(ActionsAssertion))]
    [InlineData("c2pa.actions.v2", typeof(ActionsAssertionV2))]
    [InlineData("c2pa.thumbnail.claim.123", typeof(ClaimThumbnailAssertion))]
    [InlineData("c2pa.thumbnail.ingredient.456", typeof(IngredientThumbnailAssertion))]
    [InlineData("stds.schema-org.CreativeWork", typeof(CreativeWorkAssertion))]
    [InlineData("c2pa.metadata", typeof(MetadataAssertion))]
    [InlineData("c2pa.soft-binding", typeof(SoftBindingAssertion))]
    [InlineData("c2pa.asset-type", typeof(AssetTypeAssertion))]
    [InlineData("c2pa.asset-ref", typeof(AssetReferenceAssertion))]
    [InlineData("c2pa.time-stamp", typeof(TimeStampAssertion))]
    [InlineData("c2pa.certificate-status", typeof(CertificateStatusAssertion))]
    [InlineData("c2pa.embedded-data", typeof(EmbeddedDataAssertion))]
    [InlineData("custom.assertion", typeof(CustomAssertion))]
    public void GetAssertionTypeFromLabel_ShouldReturnCorrectType(string label, Type expectedType)
    {
        // Act
        var type = JsonExtensions.GetAssertionTypeFromLabel(label);

        // Assert
        Assert.Equal(expectedType, type);
    }

    [Fact]
    public void Serialize_ShouldProduceValidJson()
    {
        // Arrange
        var obj = new { Name = "Test", Value = 42 };

        // Act
        var json = obj.ToJson();

        // Assert
        Assert.NotNull(json);
        Assert.Contains("name", json); // snake_case
        Assert.Contains("value", json);
        Assert.Contains("Test", json);
        Assert.Contains("42", json);
    }

    [Fact]
    public void Deserialize_ShouldDeserializeValidJson()
    {
        // Arrange
        var json = """{"name": "Test", "value": 42}""";

        // Act
        var obj = json.FromJson<TestObject>();

        // Assert
        Assert.NotNull(obj);
        Assert.Equal("Test", obj.Name);
        Assert.Equal(42, obj.Value);
    }

    [Fact]
    public void Deserialize_WithInvalidJson_ShouldThrowJsonException()
    {
        // Arrange
        var invalidJson = "invalid json";

        // Act & Assert
        Assert.Throws<JsonException>(() => invalidJson.FromJson<TestObject>());
    }

    [Fact]
    public void Deserialize_WithNullResult_ShouldThrowJsonException()
    {
        // Arrange
        var nullJson = "null";

        // Act & Assert
        Assert.Throws<JsonException>(() => nullJson.FromJson<TestObject>());
    }

    [Fact]
    public void JsonOptions_ShouldUseSnakeCaseNaming()
    {
        // Arrange
        var obj = new TestObject { Name = "Test", Value = 42 };

        // Act
        var json = obj.ToJson();

        // Assert
        Assert.Contains("name", json);
        Assert.Contains("value", json);
        Assert.DoesNotContain("Name", json);
        Assert.DoesNotContain("Value", json);
    }

    [Fact]
    public void JsonSerializerOptions_ShouldReturnIndependentMutableInstances()
    {
        var obj = new TestObject { Name = "Test", Value = 42 };
        var expected = obj.ToJson();

        var options = JsonExtensions.JsonSerializerOptions();
        Assert.False(options.IsReadOnly);
        Assert.NotSame(options, JsonExtensions.JsonSerializerOptions());
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.Converters.Clear();

        Assert.Equal(expected, obj.ToJson());
        Assert.Equal("Test", expected.FromJson<TestObject>().Name);
    }

    [Fact]
    public void ToJson_ShouldHonorIndentationOnEveryCall()
    {
        var obj = new TestObject { Name = "Test", Value = 42 };
        const string compact = """{"name":"Test","value":42}""";

        Assert.Equal(compact, obj.ToJson(indented: false));
        Assert.Equal("{\n  \"name\": \"Test\",\n  \"value\": 42\n}", obj.ToJson());
        Assert.Equal(compact, obj.ToJson(indented: false));
    }

    [Fact]
    public void FromJson_ShouldRejectUnmappedMembers()
    {
        Assert.Throws<JsonException>(() => """{"name":"Test","value":42,"extra":true}""".FromJson<TestObject>());
    }

    [Fact]
    public void FromJson_ShouldReuseSerializerMetadata()
    {
        const string json = """{"manifests":{}}""";
        _ = json.FromJson<ManifestStore>();

        const int calls = 10;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < calls; i++)
            _ = json.FromJson<ManifestStore>();
        var perCall = (GC.GetAllocatedBytesForCurrentThread() - before) / calls;

        Assert.True(perCall < 16 * 1024, $"FromJson allocated {perCall:N0} bytes per call, so serializer metadata is being rebuilt.");
    }

    [Theory]
    [InlineData("", new byte[] { 0 })]
    [InlineData("image/jpeg", new byte[] { 0x69, 0x6D, 0x61, 0x67, 0x65, 0x2F, 0x6A, 0x70, 0x65, 0x67, 0 })]
    [InlineData("é✓", new byte[] { 0xC3, 0xA9, 0xE2, 0x9C, 0x93, 0 })]
    public void ToUtf8CString_ShouldEncodeUtf8WithSingleTrailingNul(string value, byte[] expected)
    {
        Assert.Equal(expected, Utils.ToUtf8CString(value));
    }

    private class TestObject
    {
        public string Name { get; set; } = string.Empty;
        public int Value { get; set; }
    }
}