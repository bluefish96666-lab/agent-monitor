namespace AgentIsland.Cost;

/// Input / output / cache / hit-rate ledger for one provider window.
/// Built from local JSONL TokenEvents. Hit rate matches Tokei after Codex
/// input is split into non-cached + cached:
///   cache_read / (input + cache_write + cache_read)
public readonly record struct TokenSplit(
    long InputTokens, long OutputTokens, long CacheCreationTokens, long CacheReadTokens)
{
    public static TokenSplit Empty { get; } = new(0, 0, 0, 0);

    public long CacheTokens => CacheCreationTokens + CacheReadTokens;
    public long TotalTokens => InputTokens + OutputTokens + CacheTokens;
    public bool IsEmpty => TotalTokens == 0;

    public double HitRate
    {
        get
        {
            var denom = InputTokens + CacheCreationTokens + CacheReadTokens;
            return denom > 0 ? (double)CacheReadTokens / denom : 0;
        }
    }

    public int HitPercent => (int)Math.Round(HitRate * 100, MidpointRounding.AwayFromZero);

    public TokenSplit Add(TokenEvent tokenEvent) => new(
        InputTokens + tokenEvent.InputTokens,
        OutputTokens + tokenEvent.OutputTokens,
        CacheCreationTokens + tokenEvent.CacheCreationTokens,
        CacheReadTokens + tokenEvent.CacheReadTokens);

    public string Caption() => Localization.L10n.TrFormat(
        "in {0} · out {1} · cache {2} · {3}% hit",
        Core.Formatting.CompactTokens(InputTokens),
        Core.Formatting.CompactTokens(OutputTokens),
        Core.Formatting.CompactTokens(CacheTokens),
        HitPercent);
}
