using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Usage;

/// <summary>
/// Append-only JSONL log of fresh usage responses, one line per change:
/// <c>{"t":"&lt;ISO UTC&gt;","w":{"five_hour":{"u":6,"r":"&lt;resets_at&gt;"},...}}</c>. A response whose windows all equal
/// the previous line (utilization and reset minute) is not written. Thread-safe; <see cref="Append"/> never throws
/// (failures go to the logger). Source of <see cref="CostRatioCalculator"/>.
/// </summary>
public sealed class UsageHistoryLog
{
    private readonly object _lock = new();
    private readonly FileLogger? _log;
    private bool _lastLoaded;
    private string? _lastKey;

    public UsageHistoryLog(string filePath, FileLogger? log = null)
    {
        FilePath = filePath;
        _log = log;
    }

    /// <summary><c>%LocalAppData%\ClaudeUsageTray\usage-history.jsonl</c> (next to the <see cref="FileLogger"/> folder).</summary>
    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeUsageTray", "usage-history.jsonl");

    public string FilePath { get; }

    /// <summary>Appends the windows of <paramref name="data"/> (a fresh usage response) fetched at <paramref name="at"/>.</summary>
    public void Append(JsonObject data, DateTimeOffset at)
    {
        try
        {
            JsonObject windows = new();
            foreach (UsageWindow w in UsageFormatter.Summarize(data))
                windows[w.Key] = new JsonObject { ["u"] = w.UtilizationPercent, ["r"] = w.ResetsAtRaw };
            if (windows.Count == 0)
                return;
            string key = DedupeKey(windows);
            JsonObject line = new()
            {
                ["t"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                ["w"] = windows,
            };
            lock (_lock)
            {
                if (!_lastLoaded)
                {
                    _lastKey = ReadLastKey();
                    _lastLoaded = true;
                }
                if (key == _lastKey)
                    return;
                string? dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.AppendAllText(FilePath, line.ToJsonString() + "\n", new UTF8Encoding(false));
                _lastKey = key;
            }
        }
        catch (Exception ex)
        {
            _log?.Warn($"Usage history append failed: {ex.Message}");
        }
    }

    /// <summary>Samples with a time at or after <paramref name="since"/>, in file order. Malformed lines are skipped.</summary>
    public List<UsageHistorySample> Read(DateTimeOffset since)
    {
        List<UsageHistorySample> samples = [];
        lock (_lock)
        {
            if (!File.Exists(FilePath))
                return samples;
            foreach (string line in File.ReadLines(FilePath))
            {
                if (TryParse(line, out UsageHistorySample? sample) && sample.Time >= since)
                    samples.Add(sample);
            }
        }
        return samples;
    }

    internal static bool TryParse(string line, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out UsageHistorySample? sample)
    {
        sample = null;
        if (string.IsNullOrWhiteSpace(line))
            return false;
        try
        {
            if (JsonNode.Parse(line) is not JsonObject obj || obj["w"] is not JsonObject w
                || obj["t"] is not JsonValue tv || !tv.TryGetValue(out string? ts)
                || !DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset t))
                return false;
            Dictionary<string, UsageHistoryWindow> windows = new(StringComparer.Ordinal);
            foreach ((string key, JsonNode? value) in w)
            {
                if (value is not JsonObject win || win["u"] is not JsonValue uv || uv.GetValueKind() != JsonValueKind.Number)
                    continue;
                string? raw = win["r"] is JsonValue rv && rv.TryGetValue(out string? r) ? r : null;
                windows[key] = new UsageHistoryWindow { Utilization = uv.GetValue<double>(), ResetsAtRaw = raw, ResetsAtMinute = RoundReset(raw) };
            }
            sample = new UsageHistorySample { Time = t, Windows = windows };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Parses <c>resets_at</c> and rounds it to the nearest minute.</summary>
    internal static DateTimeOffset? RoundReset(string? raw)
    {
        if (string.IsNullOrEmpty(raw)
            || !DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
            return null;
        long ticks = (parsed.UtcTicks + TimeSpan.TicksPerMinute / 2) / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute;
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    /// <summary>Utilization + reset minute of every window, so a jittering reset fraction does not count as a change.</summary>
    private static string DedupeKey(JsonObject windows)
    {
        StringBuilder sb = new();
        foreach ((string key, JsonNode? value) in windows)
        {
            double u = value!["u"]!.GetValue<double>();
            string? raw = value["r"] is JsonValue rv && rv.TryGetValue(out string? r) ? r : null;
            sb.Append(key).Append('=').Append(u.ToString("R", CultureInfo.InvariantCulture))
              .Append('@').Append(RoundReset(raw)?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? raw ?? "").Append(';');
        }
        return sb.ToString();
    }

    private string? ReadLastKey()
    {
        if (!File.Exists(FilePath))
            return null;
        string? last = File.ReadLines(FilePath).LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        if (last is null)
            return null;
        try
        {
            return JsonNode.Parse(last)?["w"] is JsonObject w ? DedupeKey(w) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
