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

    /// <returns>The boolean value of <paramref name="name"/>, or <c>null</c> when absent or not a boolean.</returns>
    public static bool? GetBoolOrNull(this JsonObject? obj, string name)
        => obj?[name] is JsonValue value && value.TryGetValue(out bool b) ? b : null;

    /// <returns>The integer value of <paramref name="name"/> (a whole JSON number), or <c>null</c> otherwise.</returns>
    public static long? GetInt64(this JsonObject? obj, string name)
    {
        if (obj?[name] is not JsonValue value)
            return null;
        if (value.TryGetValue(out long l))
            return l;
        return value.TryGetValue(out double d) && d == Math.Floor(d) && d is >= long.MinValue and <= long.MaxValue ? (long)d : null;
    }
}
