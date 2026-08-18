using System.IO;
using AgentIsland.Core;
using AgentIsland.Cost;

namespace AgentIsland.Tests;

/// Pins Tokei-aligned local ledger math: Claude message-id dedup and
/// Codex fork/watermark accounting, plus the usage-row token split.
public static class LocalLedgerTests
{
    public static void RunAll()
    {
        ClaudeMessageIdDedup();
        CodexReplayAndFork();
        TokenSplitHitRate();
        PricingOverridesParse();
        CountdownFormat();
        Console.WriteLine("LocalLedgerTests GREEN");
    }

    private static void ClaudeMessageIdDedup()
    {
        var path = TempJsonl(new[]
        {
            ClaudeLine("msg_1", "req_a", 100, 20, 0, 400),
            ClaudeLine("msg_1", "req_b", 100, 20, 0, 400),
            ClaudeLine("msg_2", "req_c", 50, 10, 0, 0),
            ClaudeLine(null, "req_d", 7, 3, 0, 0),
            ClaudeLine(null, "req_d", 7, 3, 0, 0),
        });
        try
        {
            var events = ClaudeLogReader.ParseFileForTests(path);
            Expect(events.Count == 3, $"claude dedup kept {events.Count}, want 3");
            Expect(events.Sum(e => e.InputTokens) == 157, "100+50+7 input");
            Expect(events.Sum(e => e.CacheReadTokens) == 400, "duplicate cache not counted twice");
        }
        finally
        {
            TryDelete(path);
        }
        Console.WriteLine("PASS claude message-id dedup");
    }

    private static void CodexReplayAndFork()
    {
        var replay = TempJsonl(new[]
        {
            """{"type":"turn_context","payload":{"model":"gpt-5.4"}}""",
            CodexToken("2026-08-18T10:00:00Z", 100, 0, 10, 100, 10),
            CodexToken("2026-08-18T10:00:01Z", 100, 0, 10, 100, 10),
            CodexToken("2026-08-18T10:00:10Z", 50, 20, 5, 150, 15),
            CodexToken("2026-08-18T10:00:20Z", 30, 0, 3, 30, 3),
            CodexToken("2026-08-18T10:00:30Z", 20, 0, 2, null, null),
        });
        var fork = TempJsonl(new[]
        {
            """{"type":"session_meta","payload":{"forked_from_id":"parent-1","source":"subagent"}}""",
            """{"type":"turn_context","payload":{"model":"gpt-5.4"}}""",
            CodexToken("2026-08-18T11:00:00Z", 80, 0, 8, 80, 8),
            CodexToken("2026-08-18T11:00:01Z", 90, 0, 9, 170, 17),
            CodexToken("2026-08-18T11:00:02Z", 100, 0, 10, 270, 27),
            CodexToken("2026-08-18T11:01:00Z", 40, 10, 4, 310, 31),
        });
        try
        {
            var events = CodexLogReader.ParseFile(replay);
            Expect(events.Count == 3, $"codex watermark kept {events.Count}, want 3");
            Expect(events.Sum(e => e.InputTokens) == 150, "100+30+20 non-cached");
            Expect(events.Sum(e => e.CacheReadTokens) == 20, "cached 20");

            var child = CodexLogReader.ParseFile(fork);
            Expect(child.Count == 1, $"fork prefix dropped, got {child.Count}");
            Expect(child[0].InputTokens == 30 && child[0].CacheReadTokens == 10, "child turn after watermark");
        }
        finally
        {
            TryDelete(replay);
            TryDelete(fork);
        }
        Console.WriteLine("PASS codex replay + fork prefix");
    }

    private static void TokenSplitHitRate()
    {
        var split = new TokenSplit(100, 20, 50, 850);
        Expect(Math.Abs(split.HitRate - 0.85) < 1e-9, "hit rate 850/1000");
        Expect(split.HitPercent == 85, "hit percent");
        var ev = new TokenEvent(TriggerTool.Claude, DateTimeOffset.Now, "claude-sonnet-5", 100, 20, 50, 850);
        var summary = CostSummarizer.Summarize(new[] { ev }, ev.Timestamp.AddMinutes(1));
        Expect(summary.TodaySplit.InputTokens == 100, "today split");
        Expect(Math.Abs(summary.RecentSplit.HitRate - 0.85) < 1e-9, "recent hit rate");
        Console.WriteLine("PASS token split hit rate");
    }

    private static void PricingOverridesParse()
    {
        var parsed = Pricing.ParseOverrides("""
            {"models":{"claude-sonnet-5":{"in":9,"out":18,"cache_read":0.9,"cache_write":11}}}
            """);
        Expect(parsed.ContainsKey("claude-sonnet-5"), "override row");
        Expect(parsed["claude-sonnet-5"].Input == 9 && parsed["claude-sonnet-5"].CacheRead == 0.9,
            "in/cache_read map");
        Console.WriteLine("PASS pricing overrides parse");
    }

    private static void CountdownFormat()
    {
        Expect(Formatting.Countdown(TimeSpan.FromSeconds(45)) == "45s", "seconds");
        Expect(Formatting.Countdown(TimeSpan.FromMinutes(12)) == "12m", "minutes");
        Expect(Formatting.Countdown(TimeSpan.FromHours(2) + TimeSpan.FromMinutes(14)) == "2h 14m",
            "hours+minutes");
        Expect(Formatting.Countdown(TimeSpan.FromDays(3) + TimeSpan.FromHours(5)) == "3d 5h",
            "days+hours");
        Console.WriteLine("PASS countdown format");
    }

    private static string ClaudeLine(
        string? messageId, string? requestId,
        long input, long output, long cacheCreate, long cacheRead)
    {
        var message = new Dictionary<string, object?>
        {
            ["model"] = "claude-sonnet-5",
            ["usage"] = new Dictionary<string, long>
            {
                ["input_tokens"] = input,
                ["output_tokens"] = output,
                ["cache_creation_input_tokens"] = cacheCreate,
                ["cache_read_input_tokens"] = cacheRead,
            },
        };
        if (messageId is not null) message["id"] = messageId;
        var raw = new Dictionary<string, object?>
        {
            ["type"] = "assistant",
            ["timestamp"] = "2026-08-18T12:00:00.000Z",
            ["message"] = message,
        };
        if (requestId is not null) raw["requestId"] = requestId;
        return System.Text.Json.JsonSerializer.Serialize(raw);
    }

    private static string CodexToken(
        string ts, long lastIn, long lastCached, long lastOut, long? totalIn, long? totalOut)
    {
        var info = new Dictionary<string, object>
        {
            ["last_token_usage"] = new Dictionary<string, long>
            {
                ["input_tokens"] = lastIn,
                ["cached_input_tokens"] = lastCached,
                ["output_tokens"] = lastOut,
            },
        };
        if (totalIn is { } ti && totalOut is { } to)
        {
            info["total_token_usage"] = new Dictionary<string, long>
            {
                ["input_tokens"] = ti,
                ["output_tokens"] = to,
            };
        }
        return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["type"] = "event_msg",
            ["timestamp"] = ts,
            ["payload"] = new Dictionary<string, object>
            {
                ["type"] = "token_count",
                ["info"] = info,
            },
        });
    }

    private static string TempJsonl(IEnumerable<string> lines)
    {
        var path = Path.Combine(Path.GetTempPath(), $"agentisland-ledger-{Guid.NewGuid():N}.jsonl");
        File.WriteAllLines(path, lines);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
