"""Run both engines and reject missing, non-finite or out-of-budget results."""
import argparse
from collections import Counter
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import traceback

HERE = Path(__file__).resolve().parent
REVISION = (HERE / "financepy.rev").read_text().strip()
COUNTS = {"dv01": 14, "swap": 72, "digital": 36, "asian": 12, "variance": 2,
          "hedge": 384, "merton": 18, "sabr": 54, "fx": 42, "quanto": 30,
          "bermudan": 4, "bond": 6, "inflation": 16, "cds": 12}


def compare(expected, actual):
    if expected.keys() != actual.keys():
        raise ValueError(f"Result keys differ: {sorted(expected.keys() ^ actual.keys())[:10]}")
    if Counter(k.split("/")[0] for k in expected) != COUNTS:
        raise ValueError("Unexpected coverage. Check the fixtures and COUNTS.")
    rows = []
    for key in sorted(expected):
        value = actual[key]
        ref, atol, rtol = expected[key]
        limit = atol + rtol * abs(ref)
        if not all(math.isfinite(x) for x in (value, ref, limit)) or atol <= 0 or rtol < 0:
            raise ValueError(f"Invalid value or tolerance for {key}")
        diff = abs(value - ref)
        rows.append(dict(case=key, qfl=value, financepy=ref, absolute_error=diff,
                         relative_error=diff / abs(ref) if ref else None,
                         atol=atol, rtol=rtol, tolerance=limit, passed=diff <= limit))
    return rows


def summary(rows):
    failures = [r for r in rows if not r["passed"]]
    lines = ["# FinancePy parity", "",
             f"**{'FAIL' if failures else 'PASS'}** · {len(rows)} checks · {len(failures)} gaps",
             "", f"FinancePy commit `{REVISION}`", "",
             "| Area | Rows | Failed | Largest error / tolerance | Case |",
             "|---|---:|---:|---:|---|"]
    for area in COUNTS:
        subset = [r for r in rows if r["case"].startswith(area + "/")]
        worst = max(subset, key=lambda r: r["absolute_error"] / r["tolerance"])
        failed = sum(not r["passed"] for r in subset)
        ratio = worst["absolute_error"] / worst["tolerance"]
        lines.append(f"| {area} | {len(subset)} | {failed} | {ratio:.3g} | `{worst['case']}` |")
    for row in failures[:20]:
        lines.append(f"\n- `{row['case']}` QFL {row['qfl']:.12g}, FinancePy {row['financepy']:.12g}, "
                     f"absolute error {row['absolute_error']:.3g}, limit {row['tolerance']:.3g}")
    return "\n".join(lines) + "\n"


def load_reference(path):
    def git(*args):
        return subprocess.check_output(["git", "-C", path, *args], text=True).strip()

    if git("rev-parse", "HEAD") != REVISION or git("status", "--porcelain", "--", "financepy"):
        raise ValueError(f"Expected a clean FinancePy source tree at {REVISION}")
    sys.path.insert(0, str(path))
    import financepy
    if Path(financepy.__file__).resolve() != path / "financepy" / "__init__.py":
        raise ImportError("Unexpected FinancePy import location")
    from reference import generate
    return generate()


def run(checkout, out):
    out.mkdir(parents=True, exist_ok=True)
    for name in ("results.json", "summary.md"):
        (out / name).unlink(missing_ok=True)
    os.environ.setdefault("MPLBACKEND", "Agg")
    os.environ.setdefault("NUMBA_CACHE_DIR", str(out / "numba"))
    sys.dont_write_bytecode = True
    inputs, expected = load_reference(checkout)
    with tempfile.TemporaryDirectory() as work:
        source, target = Path(work) / "inputs.json", Path(work) / "actual.json"
        source.write_text(json.dumps(inputs, allow_nan=False))
        subprocess.run(["dotnet", "run", "--project", HERE / "harness", "-c", "Release",
                        "--", source, target], check=True, cwd=HERE)
        rows = compare(expected, json.loads(target.read_text()))
    report = summary(rows)
    (out / "results.json").write_text(json.dumps(
        dict(financepy_commit=REVISION, rows=rows), indent=2, allow_nan=False) + "\n")
    (out / "summary.md").write_text(report, encoding="utf-8")
    print(report)
    return 0 if all(r["passed"] for r in rows) else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--financepy", required=True, type=Path, help="Local FinancePy Git checkout")
    parser.add_argument("--out", type=Path, default=HERE / "out")
    args = parser.parse_args()
    try:
        return run(args.financepy.resolve(), args.out.resolve())
    except Exception:
        traceback.print_exc()
        if args.out.is_dir():
            (args.out / "summary.md").write_text(
                "# FinancePy parity failed\n\nIncomplete run. See the job log for details.\n")
        return 2


if __name__ == "__main__":
    sys.exit(main())
