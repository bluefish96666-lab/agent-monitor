#!/bin/bash
set -euo pipefail

cd "$(dirname "$0")/.."

tmpdir="$(mktemp -d)"
trap 'rm -rf "$tmpdir"' EXIT

swiftc \
    Sources/Cost/TokenEvent.swift \
    Sources/Cost/TokenSplit.swift \
    Sources/Cost/Pricing.swift \
    Sources/Cost/CostUsage.swift \
    Sources/Cost/CostBucketing.swift \
    Sources/Cost/CostSummary.swift \
    Sources/Cost/LogParseCache.swift \
    Sources/Cost/ClaudeLogReader.swift \
    Sources/Cost/CodexLogReader.swift \
    Sources/Localization/L10n.swift \
    Sources/Model/AppLanguageStore.swift \
    Tests/LocalLedgerTests.swift \
    -o "$tmpdir/local-ledger-tests"

"$tmpdir/local-ledger-tests"
