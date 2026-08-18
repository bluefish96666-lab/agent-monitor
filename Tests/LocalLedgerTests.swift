import Foundation

private enum TestFailure: Error, CustomStringConvertible {
    case assertion(String)
    var description: String {
        switch self {
        case .assertion(let message): return message
        }
    }
}

@discardableResult
private func expect(_ condition: @autoclosure () -> Bool, _ message: String) throws -> Bool {
    guard condition() else { throw TestFailure.assertion(message) }
    return true
}

private func writeJSONL(_ lines: [String], ext: String = "jsonl") throws -> URL {
    let url = FileManager.default.temporaryDirectory
        .appendingPathComponent("agentisland-ledger-\(UUID().uuidString).\(ext)")
    try (lines.joined(separator: "\n") + "\n").write(to: url, atomically: true, encoding: .utf8)
    return url
}

private func claudeLine(
    messageId: String?,
    requestId: String?,
    input: Int, output: Int,
    cacheCreate: Int = 0, cacheRead: Int = 0,
    model: String = "claude-sonnet-5"
) -> String {
    var message: [String: Any] = [
        "model": model,
        "usage": [
            "input_tokens": input,
            "output_tokens": output,
            "cache_creation_input_tokens": cacheCreate,
            "cache_read_input_tokens": cacheRead,
        ],
    ]
    if let messageId { message["id"] = messageId }
    var raw: [String: Any] = [
        "type": "assistant",
        "timestamp": "2026-08-18T12:00:00.000Z",
        "message": message,
    ]
    if let requestId { raw["requestId"] = requestId }
    let data = try! JSONSerialization.data(withJSONObject: raw)
    return String(data: data, encoding: .utf8)!
}

private func codexToken(
    ts: String,
    lastIn: Int, lastCached: Int, lastOut: Int,
    totalIn: Int?, totalOut: Int?
) -> String {
    var info: [String: Any] = [
        "last_token_usage": [
            "input_tokens": lastIn,
            "cached_input_tokens": lastCached,
            "output_tokens": lastOut,
        ],
    ]
    if let totalIn, let totalOut {
        info["total_token_usage"] = [
            "input_tokens": totalIn,
            "output_tokens": totalOut,
        ]
    }
    let raw: [String: Any] = [
        "type": "event_msg",
        "timestamp": ts,
        "payload": ["type": "token_count", "info": info],
    ]
    let data = try! JSONSerialization.data(withJSONObject: raw)
    return String(data: data, encoding: .utf8)!
}

private func testClaudeMessageIdDedup() throws {
    let url = try writeJSONL([
        claudeLine(messageId: "msg_1", requestId: "req_a", input: 100, output: 20, cacheRead: 400),
        claudeLine(messageId: "msg_1", requestId: "req_b", input: 100, output: 20, cacheRead: 400),
        claudeLine(messageId: "msg_2", requestId: "req_c", input: 50, output: 10),
        claudeLine(messageId: nil, requestId: "req_d", input: 7, output: 3),
        claudeLine(messageId: nil, requestId: "req_d", input: 7, output: 3),
    ])
    defer { try? FileManager.default.removeItem(at: url) }

    let events = ClaudeLogReader.parseFileForTests(at: url)
    try expect(events.count == 3, "message-id + request fallback should keep 3 turns, got \(events.count)")
    let input = events.reduce(0) { $0 + $1.inputTokens }
    let output = events.reduce(0) { $0 + $1.outputTokens }
    let cache = events.reduce(0) { $0 + $1.cacheReadTokens }
    try expect(input == 157, "expected 100+50+7 input, got \(input)")
    try expect(output == 33, "expected 20+10+3 output, got \(output)")
    try expect(cache == 400, "duplicate cache_read must not double-count, got \(cache)")
}

private func testClaudeSyntheticAndNoopSkipped() throws {
    let url = try writeJSONL([
        claudeLine(messageId: "msg_s", requestId: "r", input: 1, output: 1, model: "<synthetic>"),
        claudeLine(messageId: "msg_z", requestId: "r2", input: 0, output: 0),
        claudeLine(messageId: "msg_ok", requestId: "r3", input: 12, output: 4),
    ])
    defer { try? FileManager.default.removeItem(at: url) }
    let events = ClaudeLogReader.parseFileForTests(at: url)
    try expect(events.count == 1 && events[0].inputTokens == 12,
               "synthetic and noop lines must drop, got \(events.count)")
}

private func testCodexReplayAndWatermark() throws {
    let url = try writeJSONL([
        #"{"type":"turn_context","payload":{"model":"gpt-5.4"}}"#,
        codexToken(ts: "2026-08-18T10:00:00Z", lastIn: 100, lastCached: 0, lastOut: 10, totalIn: 100, totalOut: 10),
        codexToken(ts: "2026-08-18T10:00:01Z", lastIn: 100, lastCached: 0, lastOut: 10, totalIn: 100, totalOut: 10),
        codexToken(ts: "2026-08-18T10:00:10Z", lastIn: 50, lastCached: 20, lastOut: 5, totalIn: 150, totalOut: 15),
        codexToken(ts: "2026-08-18T10:00:11Z", lastIn: 50, lastCached: 20, lastOut: 5, totalIn: 150, totalOut: 15),
        codexToken(ts: "2026-08-18T10:00:20Z", lastIn: 30, lastCached: 0, lastOut: 3, totalIn: 30, totalOut: 3),
        codexToken(ts: "2026-08-18T10:00:30Z", lastIn: 20, lastCached: 0, lastOut: 2, totalIn: nil, totalOut: nil),
    ])
    defer { try? FileManager.default.removeItem(at: url) }

    let events = CodexLogReader.parseFileForTests(at: url)
    // Replay skipped; compaction (totals shrink) is growth=0 so skipped;
    // legacy line without totals still counts.
    try expect(events.count == 3, "expected 3 billed Codex events, got \(events.count)")
    let input = events.reduce(0) { $0 + $1.inputTokens }
    let cached = events.reduce(0) { $0 + $1.cacheReadTokens }
    let output = events.reduce(0) { $0 + $1.outputTokens }
    try expect(input == 100 + 30 + 20, "non-cached input 100+30+20, got \(input)")
    try expect(cached == 20, "cached portion of the second turn, got \(cached)")
    try expect(output == 10 + 5 + 2, "output 10+5+2, got \(output)")
}

private func testCodexForkPrefixDropped() throws {
    let url = try writeJSONL([
        #"{"type":"session_meta","payload":{"forked_from_id":"parent-1","source":"subagent"}}"#,
        #"{"type":"turn_context","payload":{"model":"gpt-5.4"}}"#,
        codexToken(ts: "2026-08-18T11:00:00Z", lastIn: 80, lastCached: 0, lastOut: 8, totalIn: 80, totalOut: 8),
        codexToken(ts: "2026-08-18T11:00:01Z", lastIn: 90, lastCached: 0, lastOut: 9, totalIn: 170, totalOut: 17),
        codexToken(ts: "2026-08-18T11:00:02Z", lastIn: 100, lastCached: 0, lastOut: 10, totalIn: 270, totalOut: 27),
        // Child's own turn after the copied prefix burst.
        codexToken(ts: "2026-08-18T11:01:00Z", lastIn: 40, lastCached: 10, lastOut: 4, totalIn: 310, totalOut: 31),
    ])
    defer { try? FileManager.default.removeItem(at: url) }

    let events = CodexLogReader.parseFileForTests(at: url)
    try expect(events.count == 1, "fork prefix must drop, only the child turn remains, got \(events.count)")
    try expect(events[0].inputTokens == 30, "40 last input minus 10 cached, got \(events[0].inputTokens)")
    try expect(events[0].cacheReadTokens == 10, "cached input, got \(events[0].cacheReadTokens)")
    try expect(events[0].outputTokens == 4, "child output, got \(events[0].outputTokens)")
}

private func testTokenSplitHitRate() throws {
    let claude = TokenSplit(
        inputTokens: 100, outputTokens: 20,
        cacheCreationTokens: 50, cacheReadTokens: 850
    )
    try expect(abs(claude.hitRate - 0.85) < 1e-9, "Claude hit = 850/(100+50+850)")
    try expect(claude.hitPercent == 85, "hit percent rounds to 85")
    try expect(claude.cacheTokens == 900, "cache = write + read")
    try expect(TokenSplit.compact(12_400) == "12.4k", "compact 12400")
    try expect(TokenSplit.compact(999_500) == "1M", "compact rollover")

    var cal = Calendar(identifier: .gregorian)
    cal.timeZone = .current
    let now = cal.date(from: DateComponents(year: 2026, month: 8, day: 18, hour: 15))
        ?? Date()
    let event = TokenEvent(
        provider: .claude, timestamp: now.addingTimeInterval(-120), model: "claude-sonnet-5",
        inputTokens: 100, outputTokens: 20,
        cacheCreationTokens: 50, cacheReadTokens: 850
    )
    let cost = CostSummary.summarize(events: [event], now: now)
    try expect(cost.todaySplit.inputTokens == 100, "today split carries input")
    try expect(cost.recentSplit.cacheReadTokens == 850, "5h split carries cache")
    try expect(abs(cost.recentSplit.hitRate - 0.85) < 1e-9, "summarize hit rate")
}

private func testPricingOverridesParse() throws {
    let raw: [String: Any] = [
        "models": [
            "claude-sonnet-5": [
                "in": 9.0, "out": 18.0, "cache_read": 0.9, "cache_write": 11.0,
            ],
        ],
    ]
    let parsed = Pricing.parseOverrides(raw)
    try expect(parsed["claude-sonnet-5"] != nil, "override row parses")
    try expect(parsed["claude-sonnet-5"]?.inputPerMillion == 9, "in maps to input")
    try expect(parsed["claude-sonnet-5"]?.cacheReadPerMillion == 0.9, "cache_read maps")
}

private func testDurationCountdown() throws {
    try expect(Duration.countdown(45) == "45s", "seconds")
    try expect(Duration.countdown(12 * 60) == "12m", "minutes stay single-unit")
    try expect(Duration.countdown(2 * 3600 + 14 * 60) == "2h 14m", "hours+minutes")
    try expect(Duration.countdown(3 * 86400 + 5 * 3600) == "3d 5h", "days+hours")
    try expect(Duration.countdown(2 * 3600) == "2h", "exact hours drop the zero minutes")
}

@main
private enum LocalLedgerTestRunner {
    static func main() {
        let tests: [(String, () throws -> Void)] = [
            ("claude message-id dedup", testClaudeMessageIdDedup),
            ("claude synthetic and noop skipped", testClaudeSyntheticAndNoopSkipped),
            ("codex replay + watermark", testCodexReplayAndWatermark),
            ("codex fork prefix dropped", testCodexForkPrefixDropped),
            ("token split hit rate + summarize", testTokenSplitHitRate),
            ("pricing overrides parse", testPricingOverridesParse),
            ("duration countdown", testDurationCountdown),
        ]
        do {
            for (name, test) in tests {
                try test()
                print("PASS \(name)")
            }
            print("LocalLedgerTests GREEN")
        } catch {
            fputs("LocalLedgerTests RED: \(error)\n", stderr)
            exit(1)
        }
    }
}
