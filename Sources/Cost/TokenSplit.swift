import Foundation

/// Input / output / cache / hit-rate ledger for one provider window.
/// Built from local JSONL `TokenEvent`s (Claude Code + Codex CLI), not the
/// OAuth quota endpoint. Hit rate matches Tokei's formula after we split
/// Codex `input_tokens` into non-cached + cached:
///   cache_read / (input + cache_write + cache_read)
struct TokenSplit: Codable, Equatable {
    var inputTokens: Int
    var outputTokens: Int
    var cacheCreationTokens: Int
    var cacheReadTokens: Int

    static let empty = TokenSplit(
        inputTokens: 0, outputTokens: 0,
        cacheCreationTokens: 0, cacheReadTokens: 0
    )

    var cacheTokens: Int { cacheCreationTokens + cacheReadTokens }
    var totalTokens: Int { inputTokens + outputTokens + cacheTokens }
    var isEmpty: Bool { totalTokens == 0 }

    /// 0...1. Zero when the window had no input-side tokens.
    var hitRate: Double {
        let denom = inputTokens + cacheCreationTokens + cacheReadTokens
        guard denom > 0 else { return 0 }
        return Double(cacheReadTokens) / Double(denom)
    }

    mutating func add(_ event: TokenEvent) {
        inputTokens += event.inputTokens
        outputTokens += event.outputTokens
        cacheCreationTokens += event.cacheCreationTokens
        cacheReadTokens += event.cacheReadTokens
    }

    static func summing<S: Sequence>(_ events: S) -> TokenSplit where S.Element == TokenEvent {
        var split = TokenSplit.empty
        for event in events { split.add(event) }
        return split
    }

    /// "12.4k", "211M" — same rollover as the Windows compact token helper
    /// so both usage rows print the same figure for the same count.
    static func compact(_ tokens: Int) -> String {
        let n = tokens
        if n < 1_000 { return "\(n)" }
        if n < 999_500 { return trim(Double(n) / 1_000.0) + "k" }
        if n < 999_500_000 { return trim(Double(n) / 1_000_000.0) + "M" }
        return trim(Double(n) / 1_000_000_000.0) + "B"
    }

    var hitPercent: Int { Int((hitRate * 100).rounded()) }

    private static func trim(_ value: Double) -> String {
        if value >= 100 { return String(format: "%.0f", value) }
        let formatted = String(format: "%.1f", value)
        if formatted.hasSuffix(".0") { return String(formatted.dropLast(2)) }
        return formatted
    }
}
