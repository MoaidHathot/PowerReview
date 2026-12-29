using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace PowerReview.Harness;

public static class ReviewJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) }
        };
        options.MakeReadOnly();
        return options;
    }

    // Hebrew, quotes and arrows as they are, instead of six characters for each. Reviews can't have it: their finished steps
    // are found by the exact text of what was asked.
    private static readonly JsonSerializerOptions Readable = new(Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    /// <summary>For a person or a model to read, never to put into a web page.</summary>
    public static string WriteReadable<T>(T value) => JsonSerializer.Serialize(value, Readable);
    public static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, Options)
        ?? throw new JsonException($"Expected {typeof(T).Name}.");
    /// <summary>What a model returned. Some put a fence around their JSON although they were asked not to.</summary>
    public static T ReadReply<T>(string content)
    {
        var json = content.Trim();
        if (json.StartsWith("```") && json.EndsWith("```") && json.IndexOf('\n') is int line && line >= 0 && line < json.Length - 3)
            json = json[(line + 1)..^3].Trim();
        return Read<T>(json);
    }
    public static string Schema<T>() => Options.GetJsonSchemaAsNode(typeof(T)).ToJsonString();
    public static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Options)));

    internal static object Canonical(JsonElement input) => input.ValueKind switch
    {
        JsonValueKind.Object => input.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToDictionary(p => p.Name, p => Canonical(p.Value)),
        JsonValueKind.Array => input.EnumerateArray().Select(Canonical).ToArray(),
        _ => input
    };

    public static string Required(this JsonElement element, string key) => element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
        ? value.GetString()! : throw new ArgumentException($"Missing '{key}'.");

    public static string? Optional(this JsonElement element, string key) => element.TryGetProperty(key, out var value) &&
        value.ValueKind != JsonValueKind.Null ? value.GetString() : null;
}
