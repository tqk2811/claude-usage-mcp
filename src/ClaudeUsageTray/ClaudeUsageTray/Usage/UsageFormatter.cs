using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Usage;

/// <summary>Pure formatting of the usage response, matching <c>summarize</c>/<c>toText</c> of <c>src/index.js</c>.</summary>
public static class UsageFormatter
{
    public const string SessionKey = "five_hour";
    public const string WeeklyKey = "seven_day";

    private static readonly Dictionary<string, string> _labels = new()
    {
        [SessionKey] = "5-hour session",
        [WeeklyKey] = "Weekly (all models)",
        ["seven_day_opus"] = "Weekly (Opus)",
        ["seven_day_sonnet"] = "Weekly (Sonnet)",
        ["seven_day_oauth_apps"] = "Weekly (OAuth apps)",
    };

    /// <summary>Key prefix of the per-model weekly windows taken from <c>limits[]</c>, e.g. <c>weekly_fable</c>.</summary>
    public const string ScopedWeeklyKeyPrefix = "weekly_";

    /// <summary>Window key of the Fable weekly limit.</summary>
    public const string FableWeeklyKey = ScopedWeeklyKeyPrefix + "fable";

    /// <summary>
    /// Windows with a numeric <c>utilization</c>, in response order, followed by one window per
    /// <c>limits[]</c> entry of kind <c>weekly_scoped</c> that is scoped to a model.
    /// </summary>
    public static List<UsageWindow> Summarize(JsonObject data)
    {
        List<UsageWindow> windows = [];
        foreach ((string key, JsonNode? value) in data)
        {
            if (value is not JsonObject obj || obj["utilization"] is not JsonValue utilization
                || utilization.GetValueKind() != JsonValueKind.Number)
                continue;
            string? resetsRaw = GetString(obj["resets_at"]);
            windows.Add(new UsageWindow
            {
                Key = key,
                Label = _labels.GetValueOrDefault(key, key),
                UtilizationPercent = utilization.GetValue<double>(),
                ResetsAtRaw = string.IsNullOrEmpty(resetsRaw) ? null : resetsRaw,
                ResetsAt = ParseReset(resetsRaw),
            });
        }
        if (data["limits"] is JsonArray limits)
        {
            foreach (JsonNode? node in limits)
            {
                if (node is not JsonObject limit || GetString(limit["kind"]) != "weekly_scoped")
                    continue;
                string? model = GetString(limit["scope"]?["model"]?["display_name"]);
                if (string.IsNullOrWhiteSpace(model))
                    continue;
                double? percent = GetNumber(limit["percent_precise"]) ?? GetNumber(limit["percent"]);
                if (percent is null)
                    continue;
                string key = ScopedWeeklyKey(model);
                if (windows.Any(w => w.Key == key))
                    continue;
                string? resetsRaw = GetString(limit["resets_at"]);
                windows.Add(new UsageWindow
                {
                    Key = key,
                    Label = $"Weekly ({model})",
                    UtilizationPercent = percent.Value,
                    ResetsAtRaw = string.IsNullOrEmpty(resetsRaw) ? null : resetsRaw,
                    ResetsAt = ParseReset(resetsRaw),
                });
            }
        }
        return windows;
    }

    /// <summary><c>weekly_</c> + the model name lowercased, every non-alphanumeric character turned into <c>_</c>.</summary>
    public static string ScopedWeeklyKey(string modelDisplayName)
        => ScopedWeeklyKeyPrefix + new string(modelDisplayName.Trim().ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());

    private static string? GetString(JsonNode? node)
        => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static double? GetNumber(JsonNode? node)
        => node is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : null;

    private static DateTimeOffset? ParseReset(string? raw)
        => !string.IsNullOrEmpty(raw)
            && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;

    /// <summary>The MCP <c>structuredContent</c> summary object.</summary>
    public static JsonObject ToSummaryJson(IEnumerable<UsageWindow> windows)
    {
        JsonObject result = [];
        foreach (UsageWindow w in windows)
        {
            result[w.Key] = new JsonObject
            {
                ["label"] = w.Label,
                ["utilization_percent"] = w.UtilizationPercent,
                ["resets_at"] = w.ResetsAtRaw,
                ["resets_at_local"] = w.ResetsAt is { } at ? FormatLocal(at) : null,
                ["resets_in"] = w.ResetsAt is { } at2 ? FormatRemaining(at2 - DateTimeOffset.Now) : null,
            };
        }
        return result;
    }

    public static string ToText(IEnumerable<UsageWindow> windows, JsonObject data)
    {
        string stale = data["_stale"] is JsonValue s && s.GetValueKind() == JsonValueKind.True
            ? $"(stale cache from {data["_cached_at"]}; refresh failed: {data["_error"]})\n"
            : "";
        return stale + string.Join("\n", windows.Select(w =>
            $"{w.Label}: {FormatPercent(w.UtilizationPercent)}% used"
            + (w.ResetsAt is { } at ? $", resets {FormatLocal(at)} (in {FormatRemaining(at - DateTimeOffset.Now)})" : "")));
    }

    /// <summary>Shortest round-trip form, like a JavaScript number (42, 42.5).</summary>
    public static string FormatPercent(double value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary><c>1d 2h 5m</c>; zero days/hours are left out, minutes always shown; <c>now</c> when past.</summary>
    public static string FormatRemaining(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
            return "now";
        long m = (long)Math.Floor(remaining.TotalMinutes + 0.5); // Math.round of JavaScript
        long d = m / 1440, h = m % 1440 / 60;
        List<string> parts = [];
        if (d != 0)
            parts.Add($"{d}d");
        if (h != 0)
            parts.Add($"{h}h");
        parts.Add($"{m % 60}m");
        return string.Join(' ', parts);
    }

    private static string FormatLocal(DateTimeOffset at) => at.ToLocalTime().DateTime.ToString("G", CultureInfo.CurrentCulture);
}
