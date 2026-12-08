"""Allowlist of documented differences and the pass/fail gate.

allowlist.json holds entries ``{id, area, item, case, rows, why, allow_raw}``. An entry covers every row of ``area`` whose
``item`` equals the entry's ``item`` and whose ``case`` matches the glob ``case`` (fnmatch: ``*``, ``?``; a list of globs is
allowed; omitted = any case). ``allow_raw`` lists the raw statuses the covered rows may have (default ``["gap"]``; add
``"close"`` when the convention difference is below the 1e-5 "close" tolerance but is still a documented convention).
The gate fails when:
  * a row is a ``gap`` that no entry covers (unexplained difference);
  * an entry covers a row whose raw status is not in ``allow_raw`` (the difference went away: remove the entry);
  * an entry covers a number of rows different from ``rows`` (rows appeared or disappeared: review the entry);
  * a row matches two entries (ambiguous).
Covered rows get the final status ``convention``. Entries of areas that were not run are ignored.
"""
import fnmatch
import json
import os

from .core import CONVENTION, GAP, SKIPPED

DEFAULT_ALLOWLIST = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "allowlist.json")


def load_allowlist(path=DEFAULT_ALLOWLIST):
    with open(path, encoding="utf-8") as f:
        doc = json.load(f)
    entries = doc["entries"]
    ids = [e["id"] for e in entries]
    if len(ids) != len(set(ids)):
        raise ValueError("allowlist: duplicate ids")
    for e in entries:
        for k in ("id", "area", "item", "rows", "why"):
            if k not in e:
                raise ValueError(f"allowlist entry {e.get('id')!r}: missing {k!r}")
    return entries


def _case_matches(entry, case):
    patterns = entry.get("case", "*")
    if isinstance(patterns, str):
        patterns = [patterns]
    return any(fnmatch.fnmatchcase(case, p) for p in patterns)


def apply_allowlist(rows, entries, areas_run):
    """Set ``status``/``allowlist_id`` on the rows and return the list of gate problems (empty = pass)."""
    problems = []
    matched = {e["id"]: [] for e in entries}
    by_area_item = {}
    for e in entries:
        by_area_item.setdefault((e["area"], e["item"]), []).append(e)
    for r in rows:
        if r["raw_status"] == SKIPPED:
            continue
        hits = [e for e in by_area_item.get((r["area"], r["item"]), []) if _case_matches(e, r["case"])]
        if len(hits) > 1:
            problems.append(f"ambiguous allowlist: {r['area']} | {r['item']} | {r['case']} matches "
                            + ", ".join(h["id"] for h in hits))
            continue
        if hits:
            matched[hits[0]["id"]].append(r)
    for e in entries:
        if e["area"] not in areas_run:
            continue
        rs = matched[e["id"]]
        if len(rs) != e["rows"]:
            problems.append(f"allowlist entry '{e['id']}' covers {len(rs)} rows, expected {e['rows']} "
                            "(rows appeared or disappeared: review the entry)")
        for r in rs:
            if r["raw_status"] in e.get("allow_raw", [GAP]):
                r["status"], r["allowlist_id"] = CONVENTION, e["id"]
            else:
                problems.append(f"allowlist entry '{e['id']}' is stale: {r['area']} | {r['item']} | {r['case']} is now "
                                f"{r['raw_status']} (rel diff {r['rel_diff']}); remove or narrow the entry")
    for r in rows:
        if r["status"] == GAP:
            problems.append(f"unexplained gap: {r['area']} | {r['item']} | {r['case']} | infine={r['infine']} "
                            f"quantlib={r['quantlib']} rel={r['rel_diff']}")
    return problems
