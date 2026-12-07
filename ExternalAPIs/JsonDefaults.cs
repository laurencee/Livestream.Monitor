using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ExternalAPIs;

public static class JsonDefaults
{
    internal static JsonSerializerOptions Responses { get; } = CreateResponseOptions();

    private static JsonSerializerOptions CreateResponseOptions()
    {
        var options = CreateOptions(indented: false);
        options.TypeInfoResolver = JsonTypeInfoResolver.Combine(HelixJson.Default, KickJson.Default, YouTubeJson.Default, GitHubJson.Default);
        options.MakeReadOnly();
        return options;
    }

    public static JsonSerializerOptions CreateOptions(bool indented)
    {
        return new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            WriteIndented = indented,
            // Saved files are edited by hand and never embedded in HTML, so keep text readable;
            // characters outside the Basic Multilingual Plane (e.g. emoji) are still escaped.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
    }
}
