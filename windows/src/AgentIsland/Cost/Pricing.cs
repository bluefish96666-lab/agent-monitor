using System.IO;
using AgentIsland.Core;

namespace AgentIsland.Cost;

/// Hardcoded price table (USD per million tokens), mirroring LiteLLM's
/// model_prices_and_context_window.json — identical to the macOS app's
/// table. The Claude/OpenAI rows snapshot 2026-06-10; the DeepSeek rows
/// were added 2026-08-13 from the official DeepSeek pricing page. Unknown
/// models price at $0 (ccusage parity) and are surfaced so the UI can warn
/// about unpriced spend.
public static class Pricing
{
    public static readonly DateOnly SnapshotDate = new(2026, 8, 13);

    internal sealed record Price(double Input, double Output, double CacheCreation, double CacheRead);

    private static readonly Dictionary<string, Price> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        // Anthropic
        ["claude-fable-5"] = new(10, 50, 12.5, 1.0),
        ["claude-mythos-5"] = new(10, 50, 12.5, 1.0),
        ["claude-opus-5"] = new(5, 25, 6.25, 0.5),
        ["claude-opus-4-8"] = new(5, 25, 6.25, 0.5),
        ["claude-opus-4-7"] = new(5, 25, 6.25, 0.5),
        ["claude-opus-4-6"] = new(5, 25, 6.25, 0.5),
        ["claude-opus-4-5"] = new(5, 25, 6.25, 0.5),
        ["claude-opus-4-1"] = new(15, 75, 18.75, 1.5),
        ["claude-sonnet-5"] = new(3, 15, 3.75, 0.3),
        ["claude-sonnet-4-6"] = new(3, 15, 3.75, 0.3),
        ["claude-sonnet-4-5"] = new(3, 15, 3.75, 0.3),
        ["claude-haiku-4-5"] = new(1, 5, 1.25, 0.1),
        // OpenAI
        ["gpt-5.6-sol"] = new(5, 30, 5, 0.5),
        ["gpt-5.6-terra"] = new(2.5, 15, 2.5, 0.25),
        ["gpt-5.6-luna"] = new(1, 6, 1, 0.1),
        ["gpt-5.5"] = new(5, 30, 5, 0.5),
        ["gpt-5.4"] = new(2.5, 15, 2.5, 0.25),
        ["gpt-5.2"] = new(1.75, 14, 1.75, 0.175),
        ["gpt-5.1"] = new(1.25, 10, 1.25, 0.125),
        ["gpt-5"] = new(1.25, 10, 1.25, 0.125),
        ["gpt-5.3-codex"] = new(1.75, 14, 1.75, 0.175),
        ["gpt-5.2-codex"] = new(1.75, 14, 1.75, 0.175),
        ["gpt-5.1-codex"] = new(1.25, 10, 1.25, 0.125),
        ["gpt-5.1-codex-max"] = new(1.25, 10, 1.25, 0.125),
        ["gpt-5.1-codex-mini"] = new(0.25, 2, 0.25, 0.025),
        ["gpt-5-codex"] = new(1.25, 10, 1.25, 0.125),
        ["gpt-5.4-mini"] = new(0.75, 4.5, 0.75, 0.075),
        ["gpt-5.4-nano"] = new(0.2, 1.25, 0.2, 0.02),
        ["gpt-5-mini"] = new(0.25, 2, 0.25, 0.025),
        ["gpt-5-nano"] = new(0.05, 0.4, 0.05, 0.005),
        ["gpt-5.5-pro"] = new(30, 180, 30, 3),
        ["gpt-5.4-pro"] = new(30, 180, 30, 3),
        ["gpt-5.2-pro"] = new(21, 168, 21, 0),
        ["gpt-5-pro"] = new(15, 120, 15, 0),
        // DeepSeek (official 2026-08-13). CacheCreation is 0: DeepSeek has no
        // write line item. chat/reasoner are retired aliases of v4-flash.
        ["deepseek-v4-pro"] = new(0.435, 0.87, 0, 0.003625),
        ["deepseek-v4-flash"] = new(0.14, 0.28, 0, 0.0028),
        ["deepseek-chat"] = new(0.14, 0.28, 0, 0.0028),
        ["deepseek-reasoner"] = new(0.14, 0.28, 0, 0.0028),
    };

    /// Optional local overrides. Tokei-compatible `{ "models": { "id": {
    /// "in", "out", "cache_read", "cache_write" } } }`. Looked up from
    /// AGENTISLAND_PRICING_OVERRIDES, then
    /// %USERPROFILE%\.config\agentisland\pricing_overrides.json, then
    /// %APPDATA%\AgentIsland\pricing_overrides.json.
    private static readonly Dictionary<string, Price> Overrides = LoadOverrides();

    public static double Cost(TokenEvent tokenEvent)
    {
        var name = CanonicalModelName(tokenEvent.Model);
        if (!Overrides.TryGetValue(name, out var price) && !Table.TryGetValue(name, out price))
        {
            return 0;
        }
        return (tokenEvent.InputTokens * price.Input
                + tokenEvent.OutputTokens * price.Output
                + tokenEvent.CacheCreationTokens * price.CacheCreation
                + tokenEvent.CacheReadTokens * price.CacheRead) / 1_000_000.0;
    }

    public static bool IsKnown(string model)
    {
        var name = CanonicalModelName(model);
        return Overrides.ContainsKey(name) || Table.ContainsKey(name);
    }

    internal static Dictionary<string, Price> ParseOverrides(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        var models = root.TryGetProperty("models", out var modelsEl)
            && modelsEl.ValueKind == System.Text.Json.JsonValueKind.Object
            ? modelsEl
            : root;
        var parsed = new Dictionary<string, Price>(StringComparer.OrdinalIgnoreCase);
        if (models.ValueKind != System.Text.Json.JsonValueKind.Object) return parsed;
        foreach (var entry in models.EnumerateObject())
        {
            if (entry.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            var row = entry.Value;
            var input = ReadRate(row, "in") ?? ReadRate(row, "input");
            var output = ReadRate(row, "out") ?? ReadRate(row, "output");
            if (input is null || output is null) continue;
            var cacheRead = ReadRate(row, "cache_read") ?? ReadRate(row, "cacheRead") ?? 0;
            var cacheWrite = ReadRate(row, "cache_write")
                ?? ReadRate(row, "cacheCreation")
                ?? ReadRate(row, "cache_creation")
                ?? input.Value;
            parsed[CanonicalModelName(entry.Name)] = new(input.Value, output.Value, cacheWrite, cacheRead);
        }
        return parsed;
    }

    private static double? ReadRate(System.Text.Json.JsonElement row, string key)
    {
        if (!row.TryGetProperty(key, out var value)) return null;
        return value.ValueKind == System.Text.Json.JsonValueKind.Number ? value.GetDouble() : null;
    }

    private static Dictionary<string, Price> LoadOverrides()
    {
        foreach (var path in OverridePaths())
        {
            try
            {
                if (!File.Exists(path)) continue;
                var parsed = ParseOverrides(File.ReadAllText(path));
                if (parsed.Count > 0) return parsed;
            }
            catch
            {
            }
        }
        return new Dictionary<string, Price>(StringComparer.OrdinalIgnoreCase);
    }

    internal static IEnumerable<string> OverridePaths()
    {
        var env = Environment.GetEnvironmentVariable("AGENTISLAND_PRICING_OVERRIDES");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "agentisland", "pricing_overrides.json");
        yield return Path.Combine(IslandPaths.AppSupportDir, "pricing_overrides.json");
    }

    /// Date-suffixed model ids ("claude-haiku-4-5-20251001") strip to their
    /// base form: the suffix is a dash followed by exactly 8 digits.
    public static string CanonicalModelName(string model)
    {
        if (model.Length > 9)
        {
            var suffix = model[^9..];
            if (suffix[0] == '-' && suffix[1..].All(char.IsAsciiDigit))
            {
                return model[..^9];
            }
        }
        return model;
    }
}
