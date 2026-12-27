#!/usr/bin/env python3
"""Offline DuckDB data-quality checks for MarketData raw events and 1m bars.

Requires the duckdb Python package. Stop the Worker before running this
script, because DuckDB allows only one read-write process per database file.
"""

from __future__ import annotations

import argparse
import sys
from datetime import datetime
from pathlib import Path

try:
    import duckdb
except ImportError:
    print("duckdb Python package is required: pip install duckdb")
    sys.exit(1)


def scalar(conn, sql, params):
    row = conn.execute(sql, params).fetchone()
    return None if row is None else row[0]


def build_report(database, start, end, metrics):
    lines = []
    lines.append("# MarketData Data Quality Report")
    lines.append("")
    lines.append(f"- Database: `{database}`")
    lines.append(f"- Start: {start}")
    lines.append(f"- End: {end}")
    lines.append(f"- Generated: {datetime.now().astimezone().isoformat()}")
    lines.append("")
    lines.append("## Summary")
    lines.append("")
    lines.append("| Check | Value |")
    lines.append("| --- | ---: |")
    for key, value in metrics.items():
        lines.append(f"| {key} | {value} |")
    lines.append("")

    lines.append("## Interpretation")
    lines.append("")
    lines.append(
        "- `Snapshots` is the number of distinct `(instrument_id, event_sequence)` "
        "groups.")
    lines.append(
        "- `MissingQuote`/`MissingState` count snapshots without that event kind; "
        "these may be legitimate for contracts without a quote/state.")
    lines.append(
        "- `OutOfOrder` counts per-instrument snapshot sequences that do not increase.")
    lines.append(
        "- `ReceiveBeforeExchange` counts events whose receive time is more than "
        "two seconds before exchange time (allows small exchange/local clock skew).")
    lines.append(
        "- `BarsComplete`/`BarsGap` are for `market_bars_1m` in the same range.")
    lines.append("")
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--database", required=True, help="Path to DuckDB file")
    parser.add_argument("--start", required=True, help="ISO 8601 start with offset")
    parser.add_argument("--end", required=True, help="ISO 8601 end with offset")
    parser.add_argument("--output", default="", help="Markdown output path")
    parser.add_argument(
        "--max-bars-gap-ratio",
        type=float,
        default=0.05,
        help="Warn when BarsGap / BarsTotal exceeds this ratio (default 0.05)")
    args = parser.parse_args()

    database = Path(args.database).resolve()
    if not database.exists():
        print(f"Database not found: {database}")
        return 1

    params = [args.start, args.end]
    try:
        conn = duckdb.connect(str(database), read_only=True)
    except Exception as exc:  # noqa: BLE001
        print(f"Cannot open database read-only: {exc}")
        print("Stop the Worker or copy the database before running this check.")
        return 1

    try:
        table_exists = scalar(
            conn,
            "SELECT COUNT(*) FROM information_schema.tables "
            "WHERE table_name = 'market_raw_events'",
            [])
        if not table_exists:
            print("Table market_raw_events does not exist.")
            return 1

        events = scalar(
            conn,
            "SELECT COUNT(*) FROM market_raw_events "
            "WHERE exchange_time >= CAST(? AS TIMESTAMPTZ) "
            "AND exchange_time < CAST(? AS TIMESTAMPTZ)",
            params)
        snapshots = scalar(
            conn,
            "SELECT COUNT(*) FROM ("
            "SELECT DISTINCT instrument_id, event_sequence FROM market_raw_events "
            "WHERE exchange_time >= CAST(? AS TIMESTAMPTZ) "
            "AND exchange_time < CAST(? AS TIMESTAMPTZ)) t",
            params)
        instruments = scalar(
            conn,
            "SELECT COUNT(DISTINCT instrument_id) FROM market_raw_events "
            "WHERE exchange_time >= CAST(? AS TIMESTAMPTZ) "
            "AND exchange_time < CAST(? AS TIMESTAMPTZ)",
            params)

        missing_quote, missing_state = conn.execute(
            "WITH s AS ("
            "SELECT instrument_id, event_sequence, "
            "COUNT(*) FILTER (WHERE event_kind = 'Quote') AS quotes, "
            "COUNT(*) FILTER (WHERE event_kind = 'InstrumentState') AS states "
            "FROM market_raw_events "
            "WHERE exchange_time >= CAST(? AS TIMESTAMPTZ) "
            "AND exchange_time < CAST(? AS TIMESTAMPTZ) "
            "GROUP BY instrument_id, event_sequence) "
            "SELECT COALESCE(SUM(CASE WHEN quotes = 0 THEN 1 ELSE 0 END), 0), "
            "COALESCE(SUM(CASE WHEN states = 0 THEN 1 ELSE 0 END), 0) FROM s",
            params).fetchone()

        out_of_order = scalar(
            conn,
            "WITH s AS ("
            "SELECT instrument_id, event_sequence, MIN(exchange_time) AS exchange_time "
            "FROM market_raw_events "
            "WHERE exchange_time >= CAST(? AS TIMESTAMPTZ) "
            "AND exchange_time < CAST(? AS TIMESTAMPTZ) "
            "GROUP BY instrument_id, event_sequence), "
            "o AS (SELECT instrument_id, event_sequence, "
            "LAG(event_sequence) OVER (PARTITION BY instrument_id "
            "ORDER BY exchange_time, event_sequence) AS prev FROM s) "
            "SELECT COUNT(*) FROM o WHERE prev IS NOT NULL "
            "AND event_sequence <= prev",
            params)

        receive_before = scalar(
            conn,
            "SELECT COUNT(*) FROM market_raw_events "
            "WHERE exchange_time >= CAST(? AS TIMESTAMPTZ) "
            "AND exchange_time < CAST(? AS TIMESTAMPTZ) "
            "AND receive_time < exchange_time - INTERVAL 2 SECOND",
            params)

        min_exchange, max_exchange, min_receive, max_receive = conn.execute(
            "SELECT MIN(exchange_time), MAX(exchange_time), "
            "MIN(receive_time), MAX(receive_time) FROM market_raw_events "
            "WHERE exchange_time >= CAST(? AS TIMESTAMPTZ) "
            "AND exchange_time < CAST(? AS TIMESTAMPTZ)",
            params).fetchone()

        bars_total, bars_complete, bars_gap = 0, 0, 0
        bars_table = scalar(
            conn,
            "SELECT COUNT(*) FROM information_schema.tables "
            "WHERE table_name = 'market_bars_1m'",
            [])
        if bars_table:
            bars_total, bars_complete, bars_gap = conn.execute(
                "SELECT COUNT(*), "
                "COALESCE(SUM(CASE WHEN is_complete THEN 1 ELSE 0 END), 0), "
                "COALESCE(SUM(CASE WHEN has_gap THEN 1 ELSE 0 END), 0) "
                "FROM market_bars_1m "
                "WHERE start_time >= CAST(? AS TIMESTAMPTZ) "
                "AND start_time < CAST(? AS TIMESTAMPTZ)",
                params).fetchone()

        per_instrument = conn.execute(
            "SELECT instrument_id, COUNT(*) AS events, "
            "COUNT(DISTINCT event_sequence) AS snapshots, "
            "MIN(exchange_time), MAX(exchange_time) "
            "FROM market_raw_events "
            "WHERE exchange_time >= CAST(? AS TIMESTAMPTZ) "
            "AND exchange_time < CAST(? AS TIMESTAMPTZ) "
            "GROUP BY instrument_id ORDER BY snapshots DESC",
            params).fetchall()

        metrics = {
            "Events": events,
            "Snapshots": snapshots,
            "Instruments": instruments,
            "MissingQuote": missing_quote,
            "MissingState": missing_state,
            "OutOfOrder": out_of_order,
            "ReceiveBeforeExchange": receive_before,
            "FirstExchangeTime": min_exchange,
            "LastExchangeTime": max_exchange,
            "FirstReceiveTime": min_receive,
            "LastReceiveTime": max_receive,
            "BarsTotal": bars_total,
            "BarsComplete": bars_complete,
            "BarsGap": bars_gap,
        }

        result = "PASS"
        warnings = []
        if snapshots == 0:
            result = "FAIL"
            warnings.append("No snapshots in the requested range.")
        else:
            if out_of_order:
                warnings.append("Out-of-order snapshot sequences detected.")
            if missing_quote:
                warnings.append("Snapshots without Quote detected.")
            if missing_state:
                warnings.append("Snapshots without InstrumentState detected.")
            if receive_before:
                warnings.append("Receive time precedes exchange time by >2s.")
            if bars_table and bars_total == 0:
                warnings.append("No 1m bars in the requested range.")
            if bars_table and bars_total > 0:
                gap_ratio = bars_gap / bars_total
                if gap_ratio > args.max_bars_gap_ratio:
                    warnings.append(
                        f"BarsGap {bars_gap} is {gap_ratio:.2%} of BarsTotal "
                        f"{bars_total} (threshold {args.max_bars_gap_ratio:.0%}).")
            if warnings:
                result = "WARN"

        report = build_report(database, args.start, args.end, metrics)
        report += f"\n## Result\n\n**{result}**\n"
        if warnings:
            report += "\n" + "\n".join(f"- {warning}" for warning in warnings)
            report += "\n"
        report += "\n## Per Instrument\n\n"
        report += "| InstrumentId | Events | Snapshots | First | Last |\n"
        report += "| ---: | ---: | ---: | --- | --- |\n"
        for instrument_id, event_count, snapshot_count, first, last in per_instrument[:50]:
            report += (
                f"| {instrument_id} | {event_count} | {snapshot_count} | "
                f"{first} | {last} |\n")

        if args.output:
            output = Path(args.output)
            output.parent.mkdir(parents=True, exist_ok=True)
            output.write_text(report, encoding="utf-8")
            print(f"Report: {output}")
        else:
            print(report)

        print(f"Result: {result}")
        if result == "PASS":
            return 0
        if result == "WARN":
            return 2
        return 1
    finally:
        conn.close()


if __name__ == "__main__":
    raise SystemExit(main())
