#!/usr/bin/env python3
"""QuantLib parity tool: builds and runs the InFine harness, computes the QuantLib side, compares, gates.

    python tools/QuantLibParity/run.py [--area market ...] [--out DIR] [--allowlist FILE] [--no-build] [--skip-ls]

Writes ``<out>/results.json`` (every row) and ``<out>/summary.md``. Exit status: 0 = pass, 1 = gate failed (an unexplained
gap, or an allowlist entry that is stale or no longer matches), 2 = infrastructure error (build or harness failure).
See tools/QuantLibParity/README.md.
"""
import argparse
import os
import platform
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

from parity import gate, report  # noqa: E402
from parity.areas import AREAS  # noqa: E402
from parity.core import Recorder  # noqa: E402
from parity.harness import Harness, HarnessError  # noqa: E402


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--area", action="append", choices=sorted(AREAS), metavar="AREA",
                    help="area to run (repeatable; default: all). Areas: " + ", ".join(AREAS))
    ap.add_argument("--out", default=os.path.join(HERE, "out"), help="output directory (default: tools/QuantLibParity/out)")
    ap.add_argument("--allowlist", default=gate.DEFAULT_ALLOWLIST, help="allowlist file (default: allowlist.json)")
    ap.add_argument("--no-build", action="store_true", help="reuse an existing harness build")
    ap.add_argument("--skip-ls", action="store_true",
                    help="skip the Longstaff-Schwartz cases (always skipped on arm64 hosts)")
    ap.add_argument("--force-ls", action="store_true",
                    help="run the Longstaff-Schwartz cases even on an arm64 host (needs an x64 --dotnet, e.g. a Docker wrapper)")
    ap.add_argument("--dotnet", default="dotnet", help="dotnet executable")
    args = ap.parse_args(argv)

    import QuantLib as ql
    areas = args.area or list(AREAS)
    out_dir = os.path.abspath(args.out)
    os.makedirs(out_dir, exist_ok=True)
    harness = Harness(out_dir, dotnet=args.dotnet, skip_ls=args.skip_ls, force_ls=args.force_ls)
    rows = []
    try:
        if not args.no_build:
            harness.build()
        for name in areas:
            t0 = time.time()
            rec = Recorder(name)
            AREAS[name].run(harness, rec)
            rows += rec.rows
            print(f"{name}: {len(rec.rows)} rows in {time.time() - t0:.0f}s", flush=True)
    except HarnessError as e:
        print(f"error: {e}", file=sys.stderr)
        return 2

    entries = gate.load_allowlist(args.allowlist)
    problems = gate.apply_allowlist(rows, entries, areas)
    meta = dict(quantlib=ql.__version__, host=f"{platform.system()} {platform.machine()}")
    report.write_results(rows, os.path.join(out_dir, "results.json"))
    md = report.summary_markdown(rows, problems, entries, areas, meta)
    with open(os.path.join(out_dir, "summary.md"), "w", encoding="utf-8") as f:
        f.write(md)

    totals = report.totals(rows)
    for area, c in totals.items():
        print(f"{area}: " + ", ".join(f"{k}={v}" for k, v in sorted(c.items())))
    if problems:
        print(f"\nFAIL: {len(problems)} problem(s)", file=sys.stderr)
        for p in problems:
            print("  - " + p, file=sys.stderr)
        return 1
    print(f"\nPASS: {len(rows)} comparisons, no unexplained gap. Summary: {os.path.join(out_dir, 'summary.md')}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
