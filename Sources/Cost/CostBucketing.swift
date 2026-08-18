import Foundation

/// Time-window helpers for the cost screen. Calendar-local so "today" and
/// "this month" line up with the wall clock the user is glancing at.
///
/// Aggregation lives in `CostSummary.summarize` (single-pass over all events).
/// What's left here is the chrome the cell labels need: month name + reset
/// countdowns.
enum CostBucketing {
    private static let calendar: Calendar = {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = .current
        return cal
    }()

    // Computed, not cached: a `static let` would freeze the locale at first
    // use and keep the month label in the old language after a switch.
    private static var monthFormatter: DateFormatter {
        let f = DateFormatter()
        f.locale = L10n.locale
        f.timeZone = .current
        f.setLocalizedDateFormatFromTemplate("MMM")
        return f
    }

    /// Short month name for the current month in the user's locale, e.g. "Apr".
    static func currentMonthLabel() -> String {
        monthFormatter.string(from: Date())
    }

    /// Compact "time remaining until next local midnight" — `5h`, `42m`,
    /// `12s`. Computed on demand so the panel always shows the correct
    /// countdown regardless of how stale the last refresh is.
    static func todayResetIn() -> String {
        let now = Date()
        guard let nextMidnight = calendar.nextDate(
            after: now,
            matching: DateComponents(hour: 0, minute: 0, second: 0),
            matchingPolicy: .nextTime
        ) else { return "<1d" }
        return Duration.compact(nextMidnight.timeIntervalSince(now))
    }

    /// Compact days-until-end-of-month: `12d`, `1d`. Always uses the same
    /// shape regardless of how close to month-end we are, so the cell
    /// caption never reverts to a phrase like "tomorrow".
    static func monthResetIn() -> String {
        let now = Date()
        guard let range = calendar.range(of: .day, in: .month, for: now),
              let day = calendar.dateComponents([.day], from: now).day else {
            return "1d"
        }
        let remaining = max(1, range.count - day)
        return "\(remaining)d"
    }
}

/// Shared `TimeInterval` → "Ns/Nm/Nh/Nd" formatter. Used by the cost reset
/// glyph and the usage screen's reset caption so both screens use the same
/// vocabulary for "time remaining".
enum Duration {
    static func compact(_ seconds: TimeInterval) -> String {
        if seconds < 60 { return "\(Int(seconds))s" }
        if seconds < 3600 { return "\(Int(seconds / 60))m" }
        if seconds < 86400 { return "\(Int(seconds / 3600))h" }
        return "\(Int(seconds / 86400))d"
    }

    /// Two-unit countdown for the usage-row reset caption: `2h 14m`,
    /// `3d 5h`. Single-unit below an hour so a soon reset still reads `12m`.
    static func countdown(_ seconds: TimeInterval) -> String {
        let remaining = max(0, seconds)
        if remaining < 60 { return "\(Int(remaining))s" }
        if remaining < 3600 { return "\(Int(remaining / 60))m" }
        if remaining < 86400 {
            let hours = Int(remaining / 3600)
            let minutes = Int(remaining.truncatingRemainder(dividingBy: 3600) / 60)
            return minutes > 0 ? "\(hours)h \(minutes)m" : "\(hours)h"
        }
        let days = Int(remaining / 86400)
        let hours = Int(remaining.truncatingRemainder(dividingBy: 86400) / 3600)
        return hours > 0 ? "\(days)d \(hours)h" : "\(days)d"
    }
}
