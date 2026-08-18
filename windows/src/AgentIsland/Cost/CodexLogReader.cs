using System.IO;
using AgentIsland.Core;

namespace AgentIsland.Cost;

/// Reconstructs Codex spend from rollout files. Mirrors the macOS v3
/// reader: fork/subagent files drop the copied-parent prefix, and every
/// event settles through a per-file high-water mark —
/// min(last delta, cumulative growth above the mark), never-inflates.
public static class CodexLogReader
{
    // v3: fork prefix skip + watermark accounting (macOS CodexLogReader).
    private static readonly LogParseCache Cache = new(TriggerTool.Codex, "codex-parse-cache.v3.json");

    private const string FallbackModel = "gpt-5.4";

    public static List<TokenEvent> Scan(int lookbackDays)
    {
        var cutoff = DateTimeOffset.Now.AddDays(-lookbackDays);
        var files = new List<string>();
        foreach (var root in new[] { IslandPaths.CodexSessionsRoot, IslandPaths.CodexArchivedSessionsRoot })
        {
            if (!Directory.Exists(root)) continue;
            files.AddRange(SessionScanner.SafeEnumerateFiles(root, "*.jsonl")
                .Where(path => Path.GetFileName(path).StartsWith("rollout-", StringComparison.Ordinal)));
        }
        if (files.Count == 0) return new List<TokenEvent>();
        return Cache.Walk(files, cutoff, ParseFile);
    }

    internal static List<TokenEvent> ParseFile(string path)
    {
        var currentModel = FallbackModel;
        var isForkFile = false;
        var raws = new List<RawUsageEvent>();
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (line.Length > 1_000_000) continue;
                if (!line.Contains("token_count", StringComparison.Ordinal)
                    && !line.Contains("turn_context", StringComparison.Ordinal)
                    && !line.Contains("session_meta", StringComparison.Ordinal))
                {
                    continue;
                }
                using var doc = Jsonl.TryParseLine(line);
                if (doc is null) continue;
                var root = doc.RootElement;
                var type = Jsonl.GetString(root, "type");
                if (type == "session_meta" && Jsonl.GetObject(root, "payload") is { } meta)
                {
                    var source = meta.TryGetProperty("source", out var sourceEl)
                        ? sourceEl.ToString()
                        : "";
                    if (meta.TryGetProperty("forked_from_id", out _)
                        || meta.TryGetProperty("parent_thread_id", out _)
                        || source.Contains("subagent", StringComparison.Ordinal)
                        || source.Contains("thread_spawn", StringComparison.Ordinal))
                    {
                        isForkFile = true;
                    }
                    continue;
                }
                if (type == "turn_context"
                    && Jsonl.GetObject(root, "payload") is { } context
                    && Jsonl.GetString(context, "model") is { Length: > 0 } model)
                {
                    currentModel = model;
                    continue;
                }
                if (type != "event_msg") continue;
                if (Jsonl.GetObject(root, "payload") is not { } payload) continue;
                if (Jsonl.GetString(payload, "type") != "token_count") continue;
                if (Jsonl.GetObject(payload, "info") is not { } info) continue;
                if (Jsonl.GetObject(info, "last_token_usage") is not { } last) continue;
                if (Jsonl.ParseIso8601(Jsonl.GetString(root, "timestamp")) is not { } timestamp) continue;

                (long Input, long Output)? cumulative = null;
                if (Jsonl.GetObject(info, "total_token_usage") is { } totals)
                {
                    cumulative = (
                        Jsonl.GetLong(totals, "input_tokens") ?? 0,
                        Jsonl.GetLong(totals, "output_tokens") ?? 0);
                }

                raws.Add(new RawUsageEvent(
                    timestamp,
                    currentModel,
                    Jsonl.GetLong(last, "input_tokens") ?? 0,
                    Jsonl.GetLong(last, "cached_input_tokens") ?? 0,
                    Jsonl.GetLong(last, "output_tokens") ?? 0,
                    cumulative));
            }
        }
        catch
        {
        }
        return Settle(raws, isForkFile);
    }

    private static List<TokenEvent> Settle(List<RawUsageEvent> raws, bool isForkFile)
    {
        var cut = 0;
        if (isForkFile && raws.Count >= 3)
        {
            var run = 1;
            while (run < raws.Count
                   && (raws[run].Timestamp - raws[run - 1].Timestamp).TotalSeconds <= 2.0)
            {
                run++;
            }
            if (run >= 3) cut = run;
        }

        var watermarkIn = 0L;
        var watermarkOut = 0L;
        if (cut > 0 && raws[cut - 1].Cumulative is { } seed)
        {
            watermarkIn = seed.Input;
            watermarkOut = seed.Output;
        }

        var output = new List<TokenEvent>(Math.Max(0, raws.Count - cut));
        for (var i = cut; i < raws.Count; i++)
        {
            var ev = raws[i];
            long countedInput;
            long countedOutput;
            if (ev.Cumulative is { } cum)
            {
                var growthIn = Math.Max(0, cum.Input - watermarkIn);
                var growthOut = Math.Max(0, cum.Output - watermarkOut);
                countedInput = Math.Max(0, Math.Min(ev.LastInput, growthIn));
                countedOutput = Math.Max(0, Math.Min(ev.LastOutput, growthOut));
                watermarkIn = Math.Max(watermarkIn, cum.Input);
                watermarkOut = Math.Max(watermarkOut, cum.Output);
            }
            else
            {
                countedInput = ev.LastInput;
                countedOutput = ev.LastOutput;
            }

            var countedCached = Math.Min(ev.LastCached, countedInput);
            var nonCachedInput = countedInput - countedCached;
            if (nonCachedInput == 0 && countedCached == 0 && countedOutput == 0) continue;

            output.Add(new TokenEvent(
                TriggerTool.Codex, ev.Timestamp, ev.Model,
                nonCachedInput, countedOutput, 0, countedCached));
        }
        return output;
    }

    private readonly record struct RawUsageEvent(
        DateTimeOffset Timestamp,
        string Model,
        long LastInput,
        long LastCached,
        long LastOutput,
        (long Input, long Output)? Cumulative);
}
