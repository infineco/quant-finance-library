"""Markdown summary and JSON results."""
import collections
import json
import os

from .core import CONVENTION, GAP, IDENTICAL, CLOSE, MC_CONSISTENT, SKIPPED, STATUS_ORDER

TOTAL_COLUMNS = [IDENTICAL, CLOSE, MC_CONSISTENT, CONVENTION, GAP, SKIPPED]


def _fmt(x):
    return "-" if x is None else (f"{x:.1e}" if isinstance(x, float) else str(x))


def _cell(text, n=200):
    return str(text).replace("|", "/").replace("\n", " ")[:n]


def totals(rows):
    """{area: Counter(status)} in area order of appearance."""
    out = collections.OrderedDict()
    for r in rows:
        out.setdefault(r["area"], collections.Counter())[r["status"]] += 1
    return out


def write_results(rows, path):
    with open(path, "w", encoding="utf-8") as f:
        json.dump(rows, f, indent=1, ensure_ascii=False)


def summary_markdown(rows, problems, entries, areas_run, meta):
    md = ["# QuantLib parity", ""]
    md.append(f"InFine.QuantFinance vs QuantLib {meta['quantlib']} - areas: {', '.join(areas_run)} - host: {meta['host']}.")
    md.append("")
    md.append("**Result: " + ("PASS" if not problems else f"FAIL ({len(problems)} problem(s))") + "**")
    md.append("")
    md.append("| Area | " + " | ".join(TOTAL_COLUMNS) + " | Total |")
    md.append("|---|" + "---:|" * (len(TOTAL_COLUMNS) + 1))
    grand = collections.Counter()
    for area, c in totals(rows).items():
        grand.update(c)
        md.append(f"| {area} | " + " | ".join(str(c.get(s, 0)) for s in TOTAL_COLUMNS) + f" | {sum(c.values())} |")
    md.append("| **all** | " + " | ".join(f"**{grand.get(s, 0)}**" for s in TOTAL_COLUMNS) + f" | **{sum(grand.values())}** |")
    md.append("")
    if problems:
        md += ["## Problems", ""]
        md += [f"- {_cell(p, 400)}" for p in problems]
        md.append("")
    skipped = [r for r in rows if r["status"] == SKIPPED]
    if skipped:
        md += ["## Skipped", "", f"{len(skipped)} rows not run on this host: {_cell(skipped[0]['note'])}.", ""]

    run_entries = [e for e in entries if e["area"] in areas_run]
    counts = collections.Counter(r["allowlist_id"] for r in rows if r["allowlist_id"])
    md += ["## Documented differences (allowlist)", "",
           "| Id | Area | Rows | Why |", "|---|---|---:|---|"]
    for e in run_entries:
        md.append(f"| {e['id']} | {e['area']} | {counts.get(e['id'], 0)} | {_cell(e['why'], 400)} |")
    md.append("")

    groups = collections.OrderedDict()
    for r in rows:
        groups.setdefault((r["area"], r["item"]), []).append(r)
    md += ["## Per function", "",
           "| Area | Item | Cases | Worst status | Max rel. diff | Note |", "|---|---|---:|---|---:|---|"]
    for (area, item), rs in groups.items():
        worst = min(rs, key=lambda r: STATUS_ORDER.index(r["status"]))
        rds = [r["rel_diff"] for r in rs if isinstance(r["rel_diff"], (int, float)) and r["rel_diff"] == r["rel_diff"]]
        notes = sorted({r["note"] for r in rs if r["note"] and r["status"] == worst["status"]})[:1] or \
            sorted({r["note"] for r in rs if r["note"]})[:1]
        md.append(f"| {area} | {_cell(item, 90)} | {len(rs)} | {worst['status']} | {_fmt(max(rds) if rds else None)} | "
                  f"{_cell(' ; '.join(notes), 160)} |")
    md.append("")
    return "\n".join(md)
