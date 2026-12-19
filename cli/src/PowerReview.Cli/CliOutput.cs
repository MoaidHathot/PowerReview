using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerReview.Cli;

/// <summary>
/// Shared JSON serialization options and output helpers for CLI commands.
/// All CLI output goes to stdout as JSON. Errors go to stderr.
/// </summary>
internal static class CliOutput
{
    internal static string Format { get; set; } = "json";
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>
    /// Write a result object as JSON to stdout.
    /// </summary>
    internal static void WriteJson<T>(T value)
    {
        if (Format != "json")
        {
            var data = JsonSerializer.SerializeToElement(value, JsonOptions);
            Render(data, "", 0);
            return;
        }
        var json = JsonSerializer.Serialize(value, JsonOptions);
        Console.WriteLine(json);
    }

    private static void Render(JsonElement value, string name, int depth)
    {
        var indent = new string(' ', depth * 2);
        var container = value.ValueKind is JsonValueKind.Array or JsonValueKind.Object;
        if (name != "")
        {
            var label = name.Replace('_', ' ');
            if (Format == "markdown") Console.WriteLine($"{indent}- **{label}**: {(container ? "" : value.ToString())}");
            else Console.WriteLine($"{indent}{label,-24} {(container ? "" : value.ToString())}");
        }
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var field in value.EnumerateObject()) Render(field.Value, field.Name, depth + 1);
        else if (value.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in value.EnumerateArray()) Render(item, (++i).ToString(), depth + 1);
        }
        else if (name == "") Console.WriteLine(value);
    }

    /// <summary>
    /// Write an error message to stderr and return exit code 1.
    /// </summary>
    internal static int WriteError(string message)
    {
        var error = new { error = message };
        var json = JsonSerializer.Serialize(error, JsonOptions);
        Console.Error.WriteLine(json);
        return 1;
    }

    /// <summary>
    /// Write a usage error to stderr and return exit code 2.
    /// </summary>
    internal static int WriteUsageError(string message)
    {
        var error = new { error = message };
        var json = JsonSerializer.Serialize(error, JsonOptions);
        Console.Error.WriteLine(json);
        return 2;
    }
}
