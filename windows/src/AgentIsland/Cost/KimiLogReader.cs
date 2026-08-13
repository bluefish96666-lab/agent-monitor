using System.IO;
using AgentIsland.Core;

namespace AgentIsland.Cost;

/// Reconstructs Kimi Code token consumption from its local session wire logs.
/// Kimi Code is a managed subscription (no per-token API billing), so the
/// wire carries token counts but NO cost figure — Kimi is a tokens-only
/// provider like Cursor, and SelfReportedCostUSD stays null.
///
///   %USERPROFILE%\.kimi-code\sessions\<wd_...>\<session_...>\agents\<name>\wire.jsonl
///
/// The authoritative line is `{"type":"usage.record", ...}` with
/// `usageScope:"turn"`. A sibling `usageScope:"session"` line is a whole-
/// session aggregate and is SKIPPED or it would double-count every turn.
/// `usage.inputOther` is non-cache input, `usage.output` includes reasoning,
/// `usage.inputCacheRead` is the cache-hit bucket and `usage.inputCacheCreation`
/// is the (always-0-on-this-machine) cache-write bucket.
///
/// Not routed through LogParseCache: this mirrors Pi/Grok (simple re-parse),
/// and the wire files are small. `time` is unix milliseconds.
public static class KimiLogReader
{
    private const string ModelPrefix = "kimi-code/";

    public static List<TokenEvent> Scan(int lookbackDays)
    {
        var cutoff = DateTimeOffset.Now.AddDays(-lookbackDays);
        var root = Path.Combine(IslandPaths.Home, ".kimi-code", "sessions");
        if (!Directory.Exists(root)) return new List<TokenEvent>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<TokenEvent>();
        foreach (var path in SessionScanner.SafeEnumerateFiles(root, "wire.jsonl"))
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
                if (!line.Contains("\"usage.record\"", StringComparison.Ordinal)) continue;
                using var doc = Jsonl.TryParseLine(line);
                if (doc is null) continue;
                var root = doc.RootElement;
                if (Jsonl.GetString(root, "type") != "usage.record") continue;
                // Only per-turn deltas; the session-scope record is a running
                // total that would double-count the turns.
                if (Jsonl.GetString(root, "usageScope") != "turn") continue;
                if (Jsonl.GetObject(root, "usage") is not { } usage) continue;

                var model = Jsonl.GetString(root, "model") ?? "";
                if (model.StartsWith(ModelPrefix, StringComparison.Ordinal))
                {
                    model = model[ModelPrefix.Length..];
                }
                if (model.Length == 0) continue;

                var input = Jsonl.GetLong(usage, "inputOther") ?? 0;
                var outputTokens = Jsonl.GetLong(usage, "output") ?? 0;
                var cacheWrite = Jsonl.GetLong(usage, "inputCacheCreation") ?? 0;
                var cacheRead = Jsonl.GetLong(usage, "inputCacheRead") ?? 0;
                if (input == 0 && outputTokens == 0 && cacheWrite == 0 && cacheRead == 0) continue;

                // time is unix milliseconds; range-guard so a corrupt value
                // can't throw out of FromUnixTimeMilliseconds.
                if (Jsonl.GetLong(root, "time") is not { } time
                    || time <= 0 || time > 253_402_300_799_000) continue;
                var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(time);

                // usage.record has no per-line id, so pin the dedup key to the
                // file + timestamp. Within one file the times are unique; the
                // path keeps cross-file collisions distinct.
                var dedupKey = $"{path}|{time}";

                output.Add((new TokenEvent(
                    TriggerTool.Kimi, timestamp, model,
                    input, outputTokens, cacheWrite, cacheRead, null), dedupKey));
            }
        }
        catch
        {
            // A session being written can race the reader; the next poll re-reads.
        }
        return output;
    }
}
