import Foundation

/// Walks the local Pi coding-agent session logs and emits a TokenEvent for
/// every DeepSeek-routed assistant turn that recorded usage. Pi ships its own
/// dollar figure (`usage.cost.total`), so `selfReportedCostUSD` is set
/// directly and OVERRIDES the Pricing table downstream — same contract as
/// Grok.
///
///   ~/.pi/agent/sessions/<mangled-cwd>/<timestamp>_<session-id>.jsonl
///
/// `usage.input` is cache-MISS only (Pi subtracts cache hit from the prompt
/// count before writing); `usage.cacheRead` is a separate hit bucket that
/// must NOT be zeroed; `usage.output` already includes reasoning. Only
/// `message.provider == "deepseek"` rows are taken, so Pi-routed Codex turns
/// stay with CodexLogReader (lead decision, see notes/multiagent/PLAN.md).
///
/// Per-file parse results are memoized in `pi-parse-cache.v1.json` — the
/// cached shape is this reader's own `CachedEvent`, so the self-reported
/// dollars survive the round-trip.
enum PiLogReader {
    static func scan(lookbackDays: Int = 30) -> [TokenEvent] {
        let cutoff = Date().addingTimeInterval(-Double(lookbackDays) * 86400)
        var seen = Set<String>()
        var out: [TokenEvent] = []

        LogParseCache.walk(
            roots: [sessionsRoot()],
            cutoff: cutoff,
            cacheFilename: "pi-parse-cache.v1.json",
            cacheVersion: cacheVersion,
            fileFilter: { $0.lastPathComponent.hasSuffix(".jsonl") },
            parse: parseFile(at:),
            emit: { (ev: CachedEvent) in
                guard ev.timestamp >= cutoff else { return }
                if !ev.dedupKey.isEmpty {
                    if seen.contains(ev.dedupKey) { return }
                    seen.insert(ev.dedupKey)
                }
                out.append(TokenEvent(
                    provider: .pi,
                    timestamp: ev.timestamp,
                    model: ev.model,
                    inputTokens: ev.inputTokens,
                    outputTokens: ev.outputTokens,
                    cacheCreationTokens: ev.cacheCreationTokens,
                    cacheReadTokens: ev.cacheReadTokens,
                    selfReportedCostUSD: ev.selfReportedCostUSD
                ))
            }
        )
        return out
    }

    private static func sessionsRoot() -> URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent(".pi/agent/sessions", isDirectory: true)
    }

    /// Parse one session JSONL end-to-end. Only assistant lines carrying a
    /// DeepSeek `usage` object are read; a `usage` byte-marker pre-filter
    /// keeps the JSON parse off tool-result blobs.
    private static func parseFile(at url: URL) -> [CachedEvent] {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        let formatterNoFractional = ISO8601DateFormatter()
        formatterNoFractional.formatOptions = [.withInternetDateTime]

        var out: [CachedEvent] = []
        LogParseCache.streamLines(at: url, maxLineBytes: maxUsefulLineBytes) { lineData in
            guard lineData.range(of: usageMarker) != nil,
                  lineData.range(of: deepseekMarker) != nil else { return }

            guard let raw = try? JSONSerialization.jsonObject(with: lineData) as? [String: Any],
                  raw["type"] as? String == "message",
                  let message = raw["message"] as? [String: Any],
                  message["role"] as? String == "assistant",
                  message["provider"] as? String == "deepseek",
                  let usage = message["usage"] as? [String: Any]
            else { return }

            let model = message["model"] as? String ?? ""
            guard !model.isEmpty else { return }

            let input = usage["input"] as? Int ?? 0
            let output = usage["output"] as? Int ?? 0
            let cacheWrite = usage["cacheWrite"] as? Int ?? 0
            let cacheRead = usage["cacheRead"] as? Int ?? 0
            if input == 0 && output == 0 && cacheWrite == 0 && cacheRead == 0 { return }

            // Top-level timestamp is ISO-8601; message.timestamp is unix ms.
            let timestampString = raw["timestamp"] as? String ?? ""
            guard let timestamp = formatter.date(from: timestampString)
                    ?? formatterNoFractional.date(from: timestampString) else { return }

            let cost = (usage["cost"] as? [String: Any])?["total"] as? Double
            let dedupKey = raw["id"] as? String ?? ""

            out.append(CachedEvent(
                timestamp: timestamp,
                model: model,
                inputTokens: input,
                outputTokens: output,
                cacheCreationTokens: cacheWrite,
                cacheReadTokens: cacheRead,
                selfReportedCostUSD: cost,
                dedupKey: dedupKey
            ))
        }
        return out
    }

    // MARK: - Line pre-filter

    /// Usage payloads are small; the big lines in a session stream are
    /// tool-call results, which never carry a `usage` object. Skipping them
    /// at the reader keeps peak memory flat (the Codex 1 MiB trick).
    private static let maxUsefulLineBytes = 1 << 20
    private static let usageMarker = Data("usage".utf8)
    private static let deepseekMarker = Data("deepseek".utf8)

    // MARK: - Per-file cache

    private static let cacheVersion = 1

    private struct CachedEvent: Codable {
        let timestamp: Date
        let model: String
        let inputTokens: Int
        let outputTokens: Int
        let cacheCreationTokens: Int
        let cacheReadTokens: Int
        let selfReportedCostUSD: Double?
        let dedupKey: String
    }
}
