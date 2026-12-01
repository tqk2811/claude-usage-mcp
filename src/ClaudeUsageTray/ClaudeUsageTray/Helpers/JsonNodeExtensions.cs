using System.Text.Json.Nodes;

namespace ClaudeUsageTray.Helpers;

/// <summary>Tolerant readers for <see cref="JsonObject"/> members: a missing member or one of another type gives the default.</summary>
public static class JsonNodeExtensions
{
    /// <returns>The string value of <paramref name="name"/>, or <c>null</c> when absent or not a string.</returns>
    public static string? GetString(this JsonObject? obj, string name)
        => obj?[name] is JsonValue value && value.TryGetValue(out string? s) ? s : null;

    /// <returns><c>true</c> only when <paramref name="name"/> is the JSON value <c>true</c>.</returns>
    public static bool GetBool(this JsonObject? obj, string name)
        => obj?[name] is JsonValue value && value.TryGetValue(out bool b) && b;
}
