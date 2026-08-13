using System.IO;
using AgentIsland.Core;

namespace AgentIsland.Cost;

/// Reconstructs Pi spend from DeepSeek-routed assistant turns in the local
/// session JSONL. Pi ships its own dollar figure (`usage.cost.total`), so
/// SelfReportedCostUSD is set directly and OVERRIDES the Pricing table —
/// same contract as Grok.
///
///   %USERPROFILE%\.pi\agent\sessions\&lt;mangled-cwd&gt;\&lt;timestamp&gt;_&lt;id&gt;.jsonl
///
/// `usage.input` is cache-miss only; `cacheRead` is a separate hit bucket
/// (never zeroed); `output` already includes reasoning. Only
/// `message.provider == "deepseek"` rows are taken so Pi-routed Codex turns
/// stay with CodexLogReader.
///
/// Not routed through LogParseCache: that cache's on-disk row has no cost
/// column, so a warm-cache poll would drop the self-reported dollars.
public static class PiLogReader
{
    public static List<TokenEvent> Scan(int lookbackDays)
    {
        var cutoff = DateTimeOffset.Now.AddDays(-lookbackDays);
        var root = Path.Combine(IslandPaths.Home, ".pi", "agent", "sessions");
        if (!Directory.Exists(root)) return new List<TokenEvent>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<TokenEvent>();
        foreach (var path in SessionScanner.SafeEnumerateFiles(root, "*.jsonl"))
        {
            if (SessionScanner.Mtime(path) < cutoff) continue;
            foreach (var (tokenEvent, dedupKey) in ParseFile(path))
            {
                if (tokenEvent.Timestamp < cutoff) continue;
                if (dedupKey is not null && !seen.Add(dedupKey)) continue;
                output.Add(tokenEvent);
            }
        }
        return output;
    }

    internal static List<(TokenEvent Event, string? DedupKey)> ParseFile(string path)
    {
        var output = new List<(TokenEvent, string?)>();
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (line.Length > 1_000_000) continue;
                if (!line.Contains("\"usage\"", StringComparison.Ordinal)) continue;
                if (!line.Contains("\"deepseek\"", StringComparison.Ordinal)) continue;
                using var doc = Jsonl.TryParseLine(line);
                if (doc is null) continue;
                var root = doc.RootElement;
                if (Jsonl.GetString(root, "type") != "message") continue;
                if (Jsonl.GetObject(root, "message") is not { } message) continue;
                if (Jsonl.GetString(message, "role") != "assistant") continue;
                if (Jsonl.GetString(message, "provider") != "deepseek") continue;
                if (Jsonl.GetObject(message, "usage") is not { } usage) continue;

                var model = Jsonl.GetString(message, "model") ?? "";
                if (model.Length == 0) continue;

                var input = Jsonl.GetLong(usage, "input") ?? 0;
                var outputTokens = Jsonl.GetLong(usage, "output") ?? 0;
                var cacheWrite = Jsonl.GetLong(usage, "cacheWrite") ?? 0;
                var cacheRead = Jsonl.GetLong(usage, "cacheRead") ?? 0;
                if (input == 0 && outputTokens == 0 && cacheWrite == 0 && cacheRead == 0) continue;

                // Top-level timestamp is ISO-8601; message.timestamp is unix ms.
                if (Jsonl.ParseIso8601(Jsonl.GetString(root, "timestamp")) is not { } timestamp) continue;

                double? cost = Jsonl.GetObject(usage, "cost") is { } costObj
                    ? Jsonl.GetDouble(costObj, "total")
                    : null;

                var id = Jsonl.GetString(root, "id");
                var dedupKey = id is { Length: > 0 } ? id : null;

                output.Add((new TokenEvent(
                    TriggerTool.Pi, timestamp, model,
                    input, outputTokens, cacheWrite, cacheRead, cost), dedupKey));
            }
        }
        catch
        {
            // A session being written can race the reader; the next poll re-reads.
        }
        return output;
    }
}
