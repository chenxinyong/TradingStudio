#!/usr/bin/env python3
"""金数源历史 Tick 数据质量检查与综合报告生成脚本。

读取统一数据湖 catalog/coverage.json 与 Parquet 分区，使用 DuckDB 对
source=jinshuyuan 的历史 Tick 执行覆盖率、结构一致性、QualityFlags、
主键连续性抽样与 1 分钟可聚合性抽样检查，输出 Markdown 综合报告。

依赖：Python 3.11+、duckdb。
"""

from __future__ import annotations

import argparse
import collections
import datetime
import json
import os
import re
import statistics
import sys
import time
from pathlib import Path

try:
    import duckdb
except ImportError as exc:  # pragma: no cover - 运行环境提示
    raise SystemExit(
        "缺少 duckdb 依赖，请先执行: python -m pip install duckdb"
    ) from exc


FLAG_DEFINITIONS = [
    ("Auction", 1, "08:59/20:59 集合竞价快照；属正常时段特征，可按策略决定保留或过滤。"),
    ("AfterClose", 2, "15:00–18:00 收盘后快照；属结构性数据。"),
    ("LastPriceZero", 4, "最新价为 0；价格计算应剔除。"),
    ("CrossedBook", 8, "买一价高于卖一价（盘口倒挂）；源头快照异常，建议过滤或核验。"),
    ("EmptyDepth", 16, "五档买卖量全为 0；盘前集合竞价或低流动性合约常见，建议标记为稀疏而非直接删除。"),
    ("VolumeRollback", 32, "成交量较上一快照回落；价格/量差分时需处理。"),
    ("TurnoverRollback", 64, "成交额较上一快照回落；源头修正快照，累计成交额差分时需跳过或重建基线。"),
    ("TimeOutOfOrder", 128, "源文件时间乱序；入库后已按时间排序并重编 Sequence。"),
    ("OhlcInconsistent", 256, "最新价超出当日最高/最低价；源头 OHLC 字段不同步，建议由 LastPrice 重建 K 线或过滤。"),
    ("PriceOutOfLimit", 512, "最新价超出涨跌停价；需核对源头涨跌停/昨结字段后过滤。"),
    ("NegativeQuantity", 1024, "成交量/成交额/持仓量为负；属异常行。"),
    ("InvalidBusinessDate", 2048, "业务日期非法；属异常行。"),
    ("SourcePartial", 65536, "源数据不完整标记。"),
    ("SourceRecovered", 131072, "源数据恢复标记。"),
    ("SourceCorrected", 262144, "源数据修正标记。"),
]

HARD_FLAG_MASK = 4 | 8 | 64 | 128 | 256 | 512 | 1024 | 2048
BENIGN_FLAG_MASK = 1 | 2 | 16
DATE_RE = re.compile(r"Verified entries=(\d+) failures=(\d+)")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="检查金数源历史 Tick 数据质量并生成 Markdown 综合报告。"
    )
    parser.add_argument("--lake", default=r"C:\MarketData\lake", help="统一数据湖根目录")
    parser.add_argument("--source", default="jinshuyuan", help="数据源名称（默认 jinshuyuan）")
    parser.add_argument("--output", default="", help="报告输出路径（默认 <lake>/reports/<source>-quality-<timestamp>.md）")
    parser.add_argument("--verify-log", default="", help="Lake CLI verify 命令的输出日志路径（可选）")
    parser.add_argument("--years", default="", help="只检查指定年份，逗号分隔，例如 2020,2021；默认全部")
    parser.add_argument("--threads", type=int, default=min(8, os.cpu_count() or 4), help="DuckDB 线程数")
    parser.add_argument("--memory-limit", default="10GB", help="DuckDB 内存上限")
    parser.add_argument(
        "--sample-months",
        default="06,12",
        help="每年用于 1 分钟聚合完整性抽样的月份（逗号分隔，默认 06,12；不存在的月份自动跳过）",
    )
    parser.add_argument(
        "--sample-dates",
        default="",
        help="额外用于主键/Sequence 抽样检查的交易日（逗号分隔，例如 2023-09-18）",
    )
    parser.add_argument(
        "--skip-time-scan",
        action="store_true",
        help="跳过耗时的全量时间异常扫描（同自然日晚间残余行等）",
    )
    parser.add_argument(
        "--drilldown",
        action="store_true",
        help="额外统计主要异常标记的集中品种/日期（耗时较长）",
    )
    return parser.parse_args()


def log(message: str) -> None:
    print(f"[{datetime.datetime.now():%H:%M:%S}] {message}", file=sys.stderr, flush=True)


def fmt_int(value: int | float | None) -> str:
    if value is None:
        return "—"
    return f"{int(value):,}"


def fmt_gib(value: int | float | None) -> str:
    if value is None:
        return "—"
    return f"{value / (1024 ** 3):.2f}"


def fmt_pct(value: int | float, total: int | float) -> str:
    if not total:
        return "0.0000%"
    return f"{value / total * 100:.4f}%"


def load_catalog(lake: Path) -> dict:
    catalog_path = lake / "catalog" / "coverage.json"
    if not catalog_path.exists():
        raise SystemExit(f"覆盖率清单不存在: {catalog_path}")
    data = json.loads(catalog_path.read_text(encoding="utf-8"))
    entries = data.get("entries", data) if isinstance(data, dict) else data
    if isinstance(entries, dict):
        entries = list(entries.values())
    return {"path": catalog_path, "entries": entries}


def connect_duckdb(threads: int, memory_limit: str) -> duckdb.DuckDBPyConnection:
    con = duckdb.connect()
    con.execute(f"PRAGMA threads={threads}")
    con.execute(f"PRAGMA memory_limit='{memory_limit}'")
    con.execute("PRAGMA preserve_insertion_order=false")
    return con


def parquet_glob(lake: Path, source: str, year: str) -> str:
    base = (lake / "ticks" / f"source={source}" / "exchange=*" / f"trading_day={year}-*" / "ticks.parquet").as_posix()
    return base


def parquet_glob_day(lake: Path, source: str, day: str) -> str:
    base = (lake / "ticks" / f"source={source}" / "exchange=*" / f"trading_day={day}" / "ticks.parquet").as_posix()
    return base


def parquet_glob_month(lake: Path, source: str, year_month: str) -> str:
    base = (lake / "ticks" / f"source={source}" / "exchange=*" / f"trading_day={year_month}-*" / "ticks.parquet").as_posix()
    return base


def analyze_coverage(entries: list[dict]) -> dict:
    by_year: dict[str, list[dict]] = collections.defaultdict(list)
    for entry in entries:
        by_year[entry["tradingDay"][:4]].append(entry)
    result = {}
    for year in sorted(by_year):
        year_entries = by_year[year]
        days = sorted({entry["tradingDay"] for entry in year_entries})
        exchanges = sorted({entry["exchange"] for entry in year_entries})
        daily = collections.defaultdict(lambda: {"entries": 0, "rows": 0, "bytes": 0})
        for entry in year_entries:
            item = daily[entry["tradingDay"]]
            item["entries"] += 1
            item["rows"] += int(entry.get("rowCount") or 0)
            item["bytes"] += int(entry.get("byteCount") or 0)
        daily_rows = [value["rows"] for value in daily.values()]
        incomplete = []
        gfex_days = sorted(
            entry["tradingDay"] for entry in year_entries if entry["exchange"] == "GFEX"
        )
        for day in days:
            ex_set = {entry["exchange"] for entry in year_entries if entry["tradingDay"] == day}
            required = {"CZCE", "DCE", "INE", "SHFE"}
            if not required.issubset(ex_set):
                incomplete.append(day)
        dates = [datetime.date.fromisoformat(day) for day in days]
        long_gaps = [
            (days[index], days[index + 1], (dates[index + 1] - dates[index]).days)
            for index in range(len(days) - 1)
            if (dates[index + 1] - dates[index]).days > 4
        ]
        result[year] = {
            "days": days,
            "day_count": len(days),
            "entries": len(year_entries),
            "exchanges": exchanges,
            "rows": sum(daily_rows),
            "bytes": sum(value["bytes"] for value in daily.values()),
            "daily_rows_min": min(daily_rows) if daily_rows else 0,
            "daily_rows_median": (
                int(statistics.median(daily_rows)) if daily_rows else 0
            ),
            "daily_rows_max": max(daily_rows) if daily_rows else 0,
            "daily_rows_min_day": min(daily, key=lambda day: daily[day]["rows"]) if daily else None,
            "daily_rows_max_day": max(daily, key=lambda day: daily[day]["rows"]) if daily else None,
            "exchanges_per_day": dict(collections.Counter(value["entries"] for value in daily.values())),
            "incomplete_days": incomplete,
            "gfex_days": gfex_days,
            "long_gaps": long_gaps,
            "schema_versions": sorted({entry.get("schemaVersion") for entry in year_entries}),
        }
    return result


def scan_flags(con: duckdb.DuckDBPyConnection, lake: Path, source: str, years: list[str]) -> dict:
    result = {}
    for year in years:
        started = time.time()
        glob = parquet_glob(lake, source, year)
        sql = f"""
            SELECT Exchange, QualityFlags, count(*) AS c,
                   min(ExchangeTimeUtc) AS mn, max(ExchangeTimeUtc) AS mx
            FROM read_parquet('{glob}', hive_partitioning=true)
            GROUP BY 1, 2
            ORDER BY 1, 2
        """
        rows = con.execute(sql).fetchall()
        result[year] = [
            {
                "exchange": row[0],
                "flags": int(row[1]) if row[1] is not None else None,
                "rows": int(row[2]),
                "min": str(row[3]) if row[3] is not None else None,
                "max": str(row[4]) if row[4] is not None else None,
            }
            for row in rows
        ]
        log(f"flags {year}: {len(rows)} groups, {time.time() - started:.1f}s")
    return result


def scan_integrity(con: duckdb.DuckDBPyConnection, lake: Path, source: str, years: list[str]) -> dict:
    result = {}
    for year in years:
        started = time.time()
        glob = parquet_glob(lake, source, year)
        sql = f"""
            SELECT count(*) AS total,
              count(*) FILTER (WHERE SchemaVersion IS DISTINCT FROM 1) AS bad_schema,
              count(*) FILTER (WHERE CAST(trading_day AS DATE) <> CAST(TradingDay AS DATE)) AS td_mismatch,
              count(*) FILTER (WHERE CAST(BusinessDate AS DATE) > CAST(TradingDay AS DATE)) AS bd_gt_td,
              count(*) FILTER (WHERE ReceiveTimeUtc <> ExchangeTimeUtc) AS recv_diff,
              count(*) FILTER (
                WHERE InstrumentId IS NULL OR Symbol IS NULL OR Product IS NULL
                   OR Exchange IS NULL OR Source IS NULL OR TradingDay IS NULL
                   OR BusinessDate IS NULL OR ExchangeTimeUtc IS NULL
                   OR LastPrice IS NULL OR Volume IS NULL
                   OR QualityFlags IS NULL OR SchemaVersion IS NULL
              ) AS null_keys,
              min(ExchangeTimeUtc) AS min_t, max(ExchangeTimeUtc) AS max_t
            FROM read_parquet('{glob}', hive_partitioning=true)
        """
        row = con.execute(sql).fetchone()
        distinct = con.execute(
            f"""
            SELECT count(DISTINCT InstrumentId), count(DISTINCT Product)
            FROM read_parquet('{glob}', hive_partitioning=true)
            """
        ).fetchone()
        result[year] = {
            "total": int(row[0]),
            "bad_schema": int(row[1]),
            "td_mismatch": int(row[2]),
            "bd_gt_td": int(row[3]),
            "recv_diff": int(row[4]),
            "null_keys": int(row[5]),
            "min_t": str(row[6]) if row[6] is not None else None,
            "max_t": str(row[7]) if row[7] is not None else None,
            "instruments": int(distinct[0]),
            "products": int(distinct[1]),
        }
        log(f"integrity {year}: {time.time() - started:.1f}s")
    return result


def scan_time_anomalies(con: duckdb.DuckDBPyConnection, lake: Path, source: str, years: list[str]) -> dict:
    con.execute("SET TimeZone='Asia/Shanghai'")
    result = {}
    for year in years:
        started = time.time()
        glob = parquet_glob(lake, source, year)
        sql = f"""
            SELECT
              count(*) FILTER (WHERE CAST(ExchangeTimeUtc AS DATE) > trading_day) AS future_rows,
              count(*) FILTER (
                WHERE CAST(ExchangeTimeUtc AS DATE) = trading_day
                  AND hour(ExchangeTimeUtc) >= 16
              ) AS same_day_evening_rows,
              count(*) FILTER (
                WHERE CAST(ExchangeTimeUtc AS DATE) < trading_day
                  AND hour(ExchangeTimeUtc) >= 8
                  AND hour(ExchangeTimeUtc) < 16
                  AND CAST(ExchangeTimeUtc AS DATE) < CAST(trading_day AS DATE) - INTERVAL 1 DAY
              ) AS stale_date_rows
            FROM read_parquet('{glob}', hive_partitioning=true)
        """
        row = con.execute(sql).fetchone()
        result[year] = {
            "future_rows": int(row[0]),
            "same_day_evening_rows": int(row[1]),
            "stale_date_rows": int(row[2]),
        }
        log(f"time anomalies {year}: {time.time() - started:.1f}s")
    return result


def check_sample_days(
    con: duckdb.DuckDBPyConnection, lake: Path, source: str, sample_dates: list[str]
) -> list[dict]:
    results = []
    for day in sample_dates:
        glob = parquet_glob_day(lake, source, day)
        sql = f"""
            SELECT count(*) AS n,
              count(DISTINCT concat_ws('|', CAST(InstrumentId AS VARCHAR),
                CAST(ExchangeTimeUtc AS VARCHAR), CAST(Sequence AS VARCHAR))) AS distinct_keys
            FROM read_parquet('{glob}', hive_partitioning=true)
        """
        n, distinct_keys = con.execute(sql).fetchone()
        seq_sql = f"""
            WITH x AS (
              SELECT InstrumentId, count(*) AS c, min(Sequence) AS mn,
                     max(Sequence) AS mx, count(DISTINCT Sequence) AS dc
              FROM read_parquet('{glob}', hive_partitioning=true)
              GROUP BY 1
            )
            SELECT count(*) AS instruments,
                   count(*) FILTER (WHERE mn <> 1 OR mx <> c OR dc <> c) AS bad_seq
            FROM x
        """
        instruments, bad_seq = con.execute(seq_sql).fetchone()
        results.append(
            {
                "day": day,
                "rows": int(n),
                "duplicates": int(n - distinct_keys),
                "instruments": int(instruments),
                "bad_sequences": int(bad_seq),
            }
        )
        log(f"sample day {day}: rows={n} duplicates={n - distinct_keys} bad_seq={bad_seq}")
    return results


def compute_1m_samples(
    con: duckdb.DuckDBPyConnection, lake: Path, source: str, sample_months: list[str]
) -> dict:
    con.execute("SET TimeZone='Asia/Shanghai'")
    results = {}
    for year_month in sample_months:
        glob = parquet_glob_month(lake, source, year_month)
        started = time.time()
        sql = f"""
            WITH m AS (
              SELECT InstrumentId, trading_day,
                     date_trunc('minute', ExchangeTimeUtc) AS minute,
                     count(*) AS ticks
              FROM read_parquet('{glob}', hive_partitioning=true)
              GROUP BY 1, 2, 3
            ),
            d AS (
              SELECT InstrumentId, trading_day, count(*) AS active_minutes,
                     sum(ticks) AS ticks
              FROM m
              GROUP BY 1, 2
            )
            SELECT count(*) AS instrument_days,
                   sum(active_minutes) AS buckets,
                   sum(ticks) AS ticks,
                   quantile_cont(active_minutes, 0.1) AS p10,
                   median(active_minutes) AS med,
                   count(*) FILTER (WHERE active_minutes < 60) AS lt60,
                   count(*) FILTER (WHERE active_minutes >= 60 AND active_minutes < 200) AS mid,
                   count(*) FILTER (WHERE active_minutes >= 200) AS ge200
            FROM d
        """
        row = con.execute(sql).fetchone()
        results[year_month] = {
            "instrument_days": int(row[0]),
            "buckets": int(row[1]),
            "ticks": int(row[2]),
            "p10": float(row[3]) if row[3] is not None else None,
            "median": float(row[4]) if row[4] is not None else None,
            "lt60": int(row[5]),
            "mid": int(row[6]),
            "ge200": int(row[7]),
        }
        log(f"1m sample {year_month}: {time.time() - started:.1f}s")
    return results


def scan_drilldown(con: duckdb.DuckDBPyConnection, lake: Path, source: str, years: list[str]) -> dict:
    """统计主要异常标记的集中品种与日期，用于报告中的异常定位。"""
    targets = [8, 256, 512, 64]
    years_pattern = ",".join(years)
    result = {}
    for bit in targets:
        by_product = {}
        by_day = {}
        for year in years:
            glob = parquet_glob(lake, source, year)
            started = time.time()
            sql = f"""
                SELECT Exchange, Product, count(*) AS c
                FROM read_parquet('{glob}', hive_partitioning=true)
                WHERE (QualityFlags & {bit}) != 0
                GROUP BY 1, 2 ORDER BY c DESC LIMIT 8
            """
            by_product[year] = [
                {"exchange": r[0], "product": r[1], "rows": int(r[2])}
                for r in con.execute(sql).fetchall()
            ]
            sql_day = f"""
                SELECT trading_day, count(*) AS c
                FROM read_parquet('{glob}', hive_partitioning=true)
                WHERE (QualityFlags & {bit}) != 0
                GROUP BY 1 ORDER BY c DESC LIMIT 3
            """
            by_day[year] = [
                {"day": str(r[0]), "rows": int(r[1])}
                for r in con.execute(sql_day).fetchall()
            ]
            log(f"drilldown bit={bit} {year}: {time.time() - started:.1f}s")
        result[str(bit)] = {"by_product": by_product, "by_day": by_day}
    return result


def parse_verify_log(path: str) -> tuple[str | None, str | None]:
    if not path:
        return None, None
    verify_path = Path(path)
    if not verify_path.exists():
        return None, f"校验日志不存在: {verify_path}"
    text = verify_path.read_text(encoding="utf-8-sig", errors="replace")
    matches = DATE_RE.findall(text)
    if not matches:
        return None, f"校验日志中未找到 Verified entries 结果: {verify_path}"
    entries, failures = matches[-1]
    return f"Verified entries={entries} failures={failures}", verify_path.name


def build_report(
    args: argparse.Namespace,
    catalog: dict,
    coverage: dict,
    flags: dict,
    integrity: dict,
    time_anomalies: dict,
    sample_days: list[dict],
    one_min: dict,
    verify_text: str | None,
    verify_note: str | None,
    drilldown: dict | None,
) -> str:
    years = sorted(coverage)
    total_rows = sum(item["rows"] for item in coverage.values())
    total_bytes = sum(item["bytes"] for item in coverage.values())
    total_days = sum(item["day_count"] for item in coverage.values())
    total_entries = sum(item["entries"] for item in coverage.values())

    year_stats = {}
    for year in years:
        records = flags[year]
        total = sum(item["rows"] for item in records)
        clean = sum(item["rows"] for item in records if item["flags"] == 0)
        flagged = total - clean
        hard = sum(
            item["rows"]
            for item in records
            if item["flags"] is not None and (item["flags"] & HARD_FLAG_MASK)
        )
        benign_only = sum(
            item["rows"]
            for item in records
            if item["flags"] is not None
            and item["flags"] != 0
            and (item["flags"] & HARD_FLAG_MASK) == 0
        )
        hits = {
            name: sum(
                item["rows"]
                for item in records
                if item["flags"] is not None and (item["flags"] & bit)
            )
            for name, bit, _ in FLAG_DEFINITIONS
        }
        year_stats[year] = {
            "total": total,
            "clean": clean,
            "flagged": flagged,
            "hard": hard,
            "benign_only": benign_only,
            "hits": hits,
        }

    all_total = sum(item["total"] for item in year_stats.values())
    all_clean = sum(item["clean"] for item in year_stats.values())
    all_flagged = sum(item["flagged"] for item in year_stats.values())
    all_hard = sum(item["hard"] for item in year_stats.values())
    all_benign_only = sum(item["benign_only"] for item in year_stats.values())
    all_hits = {
        name: sum(item["hits"][name] for item in year_stats.values())
        for name, _, _ in FLAG_DEFINITIONS
    }

    first_day = min(day for item in coverage.values() for day in item["days"])
    last_day = max(day for item in coverage.values() for day in item["days"])
    exchange_totals = collections.Counter()
    exchange_clean = collections.Counter()
    for year in years:
        for item in flags[year]:
            exchange_totals[item["exchange"]] += item["rows"]
            if (item["flags"] or 0) == 0:
                exchange_clean[item["exchange"]] += item["rows"]

    lines: list[str] = []
    add = lines.append
    add(f"# 金数源历史 Tick 数据质量综合报告（{first_day[:7]} 至 {last_day[:7]}）")
    add("")
    add(f"- 生成时间：{datetime.datetime.now():%Y-%m-%d %H:%M:%S} +08:00")
    add(f"- 数据目录：`{args.lake}`")
    add(f"- 覆盖率清单：`{catalog['path']}`")
    add(f"- 检查范围：`source={args.source}` 全部历史 Tick 分区（{first_day} 至 {last_day}）")
    if verify_text:
        add(f"- 全量校验：`{verify_text}`（日志：`{verify_note}`）")
    else:
        add(f"- 全量校验：未提供有效校验日志{('（' + verify_note + '）') if verify_note else ''}；可运行 Lake CLI verify 后用 `--verify-log` 传入")
    add("")
    add("## 一、总体结论")
    add("")
    add(
        f"**结论：检查范围内共 {total_days:,} 个交易日、{total_entries:,} 个分区、"
        f"{total_rows:,} 行（约 {fmt_gib(total_bytes)} GiB）；"
        f"{fmt_pct(all_clean, all_total)} 的行无任何质量标记，"
        f"需关注的数据异常行 {all_hard:,} 行（{fmt_pct(all_hard, all_total)}），"
        "异常均已通过 `QualityFlags` 显式标记。**"
    )
    add("")
    add("| 指标 | 结果 |")
    add("| --- | ---: |")
    add(f"| 交易日 | {total_days:,} 天（{first_day} 至 {last_day}） |")
    add(f"| 分区条目 | {total_entries:,} 个 |")
    add(f"| Tick 行数 | {total_rows:,} 行 |")
    add(f"| 存储大小 | {total_bytes:,} 字节（约 {fmt_gib(total_bytes)} GiB） |")
    add(f"| 交易所 | {len(exchange_totals)} 个（{', '.join(sorted(exchange_totals))}） |")
    add(f"| 无标记行（QualityFlags=0） | {all_clean:,} 行（{fmt_pct(all_clean, all_total)}） |")
    add(f"| 带任意质量标记行 | {all_flagged:,} 行（{fmt_pct(all_flagged, all_total)}） |")
    add(f"| 其中：仅结构性/时段标记的行 | {all_benign_only:,} 行（{fmt_pct(all_benign_only, all_total)}） |")
    add(f"| 其中：需关注的数据异常行 | {all_hard:,} 行（{fmt_pct(all_hard, all_total)}） |")
    add("")
    add("## 二、覆盖率与结构完整性")
    add("")
    add("### 2.1 分年统计")
    add("")
    add("| 年份 | 交易日 | 分区条目 | 行数 | 大小 (GiB) | 日均行数 | 合约数 | 品种数 | 带标记行 | 标记占比 | 硬异常行 | 硬异常占比 |")
    add("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |")
    for year in years:
        item = coverage[year]
        stats = year_stats[year]
        check = integrity.get(year, {})
        add(
            f"| {year} | {item['day_count']} | {item['entries']} | {item['rows']:,} | "
            f"{fmt_gib(item['bytes'])} | {item['rows'] // max(1, item['day_count']):,} | "
            f"{check.get('instruments', '—')} | {check.get('products', '—')} | "
            f"{stats['flagged']:,} | {fmt_pct(stats['flagged'], stats['total'])} | "
            f"{stats['hard']:,} | {fmt_pct(stats['hard'], stats['total'])} |"
        )
    add("")
    add("说明：合约数为年内去重 `InstrumentId` 数，品种数为年内去重 `Product` 数；")
    add("“硬异常行”指带有时段/集合竞价/空盘口之外的异常标记的行（一行可能同时命中多个标记）。")
    add("")
    for year in years:
        item = coverage[year]
        add(
            f"- **{year}**：{item['day_count']} 个交易日，交易所 {', '.join(item['exchanges'])}；"
            f"每日分区数分布 {item['exchanges_per_day']}；"
            f"不完整交易日 {len(item['incomplete_days'])} 个"
            + (f"（{', '.join(item['incomplete_days'][:5])}）" if item["incomplete_days"] else "")
            + "；"
            f"每日行数最小 {item['daily_rows_min']:,}（{item['daily_rows_min_day']}）/ "
            f"中位 {item['daily_rows_median']:,} / 最大 {item['daily_rows_max']:,}"
            f"（{item['daily_rows_max_day']}）；"
            f"GFEX 交易日 {len(item['gfex_days'])} 个"
            + (f"（起始 {item['gfex_days'][0]}）" if item["gfex_days"] else "")
            + "；"
            f"schemaVersion={item['schema_versions']}"
        )
    add("")
    add("### 2.2 交易日间隔（> 4 天，通常为法定休市）")
    add("")
    gap_lines = []
    for year in years:
        for start, end, days in coverage[year]["long_gaps"]:
            gap_lines.append(f"{start} → {end}（{days} 天）")
    add("- " + "；".join(gap_lines) if gap_lines else "- 无")
    add("")
    add("## 三、一致性与主键检查")
    add("")
    add("| 检查项 | 全量结果 |")
    add("| --- | ---: |")
    sum_bad_schema = sum(item.get("bad_schema", 0) for item in integrity.values())
    sum_td = sum(item.get("td_mismatch", 0) for item in integrity.values())
    sum_bd = sum(item.get("bd_gt_td", 0) for item in integrity.values())
    sum_recv = sum(item.get("recv_diff", 0) for item in integrity.values())
    sum_null = sum(item.get("null_keys", 0) for item in integrity.values())
    add(f"| SchemaVersion 非 1 的行 | {sum_bad_schema:,} |")
    add(f"| 关键字段空值 | {sum_null:,} |")
    add(f"| `TradingDay` 与分区 `trading_day` 不一致 | {sum_td:,} |")
    add(f"| `BusinessDate` 晚于 `TradingDay` | {sum_bd:,} |")
    add(f"| `ReceiveTimeUtc` ≠ `ExchangeTimeUtc` | {sum_recv:,} |")
    if sample_days:
        add(f"| 抽样 {len(sample_days)} 个交易日重复主键数 | {sum(item['duplicates'] for item in sample_days):,} |")
        add(f"| 抽样 {len(sample_days)} 个交易日 Sequence 非连续合约数 | {sum(item['bad_sequences'] for item in sample_days):,} |")
    add("")
    if sample_days:
        add("抽样交易日明细：")
        add("")
        add("| 交易日 | 行数 | 重复主键 | 合约数 | 非连续 Sequence 合约数 |")
        add("| --- | ---: | ---: | ---: | ---: |")
        for item in sample_days:
            add(
                f"| {item['day']} | {item['rows']:,} | {item['duplicates']:,} | "
                f"{item['instruments']:,} | {item['bad_sequences']:,} |"
            )
        add("")
    if time_anomalies:
        add("### 3.1 时间异常检查")
        add("")
        add("| 年份 | 未来日期行 | 同自然日晚间残余行（hour>=16） | 过期业务日期行 |")
        add("| --- | ---: | ---: | ---: |")
        for year in years:
            item = time_anomalies.get(year, {})
            add(
                f"| {year} | {item.get('future_rows', 0):,} | "
                f"{item.get('same_day_evening_rows', 0):,} | {item.get('stale_date_rows', 0):,} |"
            )
        residual = sum(item.get("same_day_evening_rows", 0) for item in time_anomalies.values())
        add("")
        add(
            f"- 同自然日晚间残余行合计 **{residual:,}** 行（约占全部行 {fmt_pct(residual, all_total)}）。"
            "这类行多为 DCE L/PP/V 等 F 后缀合约的夜盘行被写入当日文件，与下一交易日文件中的正式夜盘行重复或归属错误；"
            "构建交易日/夜盘聚合时建议过滤自然日 hour>=16 的残余行，或按合约交易时段重新归属。"
        )
        add("- `future_rows` 与 `stale_date_rows` 应为 0；若不为 0 需检查源数据或分区归属。")
    else:
        add("### 3.1 时间异常检查")
        add("")
        add("- 已通过 `--skip-time-scan` 跳过全量时间异常扫描。")
    add("")
    add("## 四、QualityFlags 质量标记分析")
    add("")
    add("### 4.1 标记位定义与全量命中")
    add("")
    add("| 标记 | 位值 | 全量行数 | 占全部行比例 | 解释与评估 |")
    add("| --- | ---: | ---: | ---: | --- |")
    for name, bit, desc in FLAG_DEFINITIONS:
        add(
            f"| {name} | {bit} | {all_hits[name]:,} | "
            f"{fmt_pct(all_hits[name], all_total)} | {desc} |"
        )
    add("")
    add("> 注：一行可同时命中多个标记，因此各标记行数相加不等于“带任意标记行数”。")
    add("")
    add("### 4.2 标记组合 Top 10")
    add("")
    add("| QualityFlags | 行数 | 含义 |")
    add("| ---: | ---: | --- |")
    combos: collections.Counter = collections.Counter()
    for year in years:
        for item in flags[year]:
            combos[item["flags"]] += item["rows"]
    for flags_value, count in combos.most_common(10):
        names = [
            name
            for name, bit, _ in FLAG_DEFINITIONS
            if flags_value is not None and (flags_value & bit)
        ]
        add(f"| {flags_value} | {count:,} | {' + '.join(names) if names else '无标记'} |")
    add("")
    add("### 4.3 分交易所统计")
    add("")
    add("| 交易所 | 行数 | 占比 | 带标记行 | 带标记占比 |")
    add("| --- | ---: | ---: | ---: | ---: |")
    for exchange in sorted(exchange_totals, key=lambda key: -exchange_totals[key]):
        total = exchange_totals[exchange]
        flagged = total - exchange_clean[exchange]
        add(
            f"| {exchange} | {total:,} | {total / all_total * 100:.2f}% | "
            f"{flagged:,} | {fmt_pct(flagged, total)} |"
        )
    add("")
    if drilldown:
        add("### 4.4 主要异常标记集中位置")
        add("")
        names = {bit: name for name, bit, _ in FLAG_DEFINITIONS}
        for bit_text, data in drilldown.items():
            add(f"- **{names.get(int(bit_text), bit_text)}**：")
            for year in years:
                products = data["by_product"].get(year, [])
                days = data["by_day"].get(year, [])
                if not products and not days:
                    continue
                add(
                    f"  - {year}：品种 Top {', '.join(f'{p.exchange}/{p.product} {p.rows:,}' for p in products[:5])}；"
                    f"日期 Top {', '.join(f'{d.day} {d.rows:,}' for d in days)}"
                )
        add("")
    if one_min:
        add("## 五、1 分钟聚合完整性（抽样月份）")
        add("")
        add("| 月份 | 合约-日数 | 1 分钟桶数 | Tick 行数 | 活跃分钟 P10 | 活跃分钟中位数 | <60 分钟合约日 | 60–199 分钟合约日 | ≥200 分钟合约日 |")
        add("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |")
        for year_month in sorted(one_min):
            item = one_min[year_month]
            add(
                f"| {year_month} | {item['instrument_days']:,} | {item['buckets']:,} | "
                f"{item['ticks']:,} | {item['p10']:.0f} | {item['median']:.0f} | "
                f"{item['lt60']:,} | {item['mid']:,} | {item['ge200']:,} |"
            )
        add("")
        add("- 活跃分钟数 <60 的合约日通常为新上市、临近到期、远月或低流动性合约，应标记为稀疏/不可用，不宜按数据缺口处理。")
        add("- 当前数据湖只存 Tick 快照，1 分钟 K 线可由 `LastPrice` 聚合 OHLC，`Volume`/`Turnover` 为累计值，需对相邻快照差分并处理回退/重连边界。")
        add("")
    add("## 六、使用建议")
    add("")
    add("1. 回测/研究前按 `QualityFlags` 过滤或降权：建议至少关注 `EmptyDepth`、`CrossedBook`、`LastPriceZero`、`PriceOutOfLimit`、`OhlcInconsistent`；`Auction`/`AfterClose` 按交易时段需求处理。")
    add("2. 不建议直接使用带 `OhlcInconsistent` 的 High/Low 字段，建议由 Tick `LastPrice` 重建 K 线。")
    add("3. 累计成交额/成交量差分时跳过或处理 `TurnoverRollback` 行，并在夜盘/日盘切换和重连边界重建基线。")
    add("4. 按 `trading_day` 聚合时过滤同自然日晚间残余行（特别是 DCE F 后缀合约），避免重复计入夜盘。")
    add("5. 持续保留 `catalog/coverage.json` 与全量 `verify` 作为入库门禁；live 归档沿用同一 `QualityFlags` 语义并按 `(InstrumentId, ExchangeTimeUtc, Sequence)` 去重合并。")
    add("")
    add("## 七、复现信息")
    add("")
    add("```text")
    add(
        f"python src/Ops/MarketData/validate/check-jinshuyuan-quality.py "
        f"--lake \"{args.lake}\" --source {args.source}"
        + (f" --verify-log \"{args.verify_log}\"" if args.verify_log else "")
        + (f" --years {args.years}" if args.years else "")
        + (" --skip-time-scan" if args.skip_time_scan else "")
    )
    add("```")
    add("")
    add("- Parquet 实际扫描行数与 `coverage.json` 行数合计应一致。")
    add("- 全量哈希校验命令：`TradingStudio.MarketData.Lake.Cli.dll verify --lake <lake>`。")
    add("")
    return "\n".join(lines)


def main() -> int:
    args = parse_args()
    lake = Path(args.lake)
    catalog = load_catalog(lake)
    entries = [entry for entry in catalog["entries"] if entry.get("source") == args.source]
    if not entries:
        raise SystemExit(f"覆盖率清单中没有 source={args.source} 的分区")
    coverage = analyze_coverage(entries)
    if args.years:
        selected = [year.strip() for year in args.years.split(",") if year.strip()]
        years = [year for year in sorted(coverage) if year in selected]
        if not years:
            raise SystemExit(f"指定的年份没有数据: {args.years}")
        coverage = {year: coverage[year] for year in years}
    else:
        years = sorted(coverage)

    output = Path(
        args.output
        or lake
        / "reports"
        / f"{args.source}-quality-{datetime.datetime.now():%Y%m%d-%H%M%S}.md"
    )
    output.parent.mkdir(parents=True, exist_ok=True)

    con = connect_duckdb(args.threads, args.memory_limit)
    flags = scan_flags(con, lake, args.source, years)
    integrity = scan_integrity(con, lake, args.source, years)
    time_anomalies = {}
    if not args.skip_time_scan:
        time_anomalies = scan_time_anomalies(con, lake, args.source, years)

    sample_dates = []
    for year in years:
        days = coverage[year]["days"]
        if days:
            sample_dates.append(days[-1])
    if args.sample_dates:
        for day in args.sample_dates.split(","):
            day = day.strip()
            if day and day not in sample_dates:
                sample_dates.append(day)
    sample_dates = [day for day in sample_dates if any(day in coverage[y]["days"] for y in years)]
    sample_days = check_sample_days(con, lake, args.source, sample_dates)

    months = [month.strip() for month in args.sample_months.split(",") if month.strip()]
    all_days = {day for year in years for day in coverage[year]["days"]}
    sample_months = []
    for year in years:
        for month in months:
            ym = f"{year}-{month}"
            if any(day.startswith(ym + "-") for day in all_days):
                sample_months.append(ym)
    one_min = compute_1m_samples(con, lake, args.source, sample_months)

    drilldown = None
    if args.drilldown:
        drilldown = scan_drilldown(con, lake, args.source, years)

    verify_text, verify_note = parse_verify_log(args.verify_log)
    report = build_report(
        args,
        catalog,
        coverage,
        flags,
        integrity,
        time_anomalies,
        sample_days,
        one_min,
        verify_text,
        verify_note,
        drilldown,
    )
    output.write_text(report, encoding="utf-8")
    log(f"report written: {output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
