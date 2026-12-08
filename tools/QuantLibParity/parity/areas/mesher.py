"""Numerics: finite-difference grids (Fdm1dMesher) vs QuantLib Uniform1dMesher / Concentrating1dMesher, node by node.

One row per configuration: the worst node (largest |difference| / max(1, |QuantLib node|)) of the InFine grid against the
QuantLib grid; the row is ``identical`` when every node agrees to 1e-9 relative (or 1e-12 absolute). Configurations: the
ones of Fdm1dMesherTests plus 30 seeded random ones (sizes 3..300, concentration point inside the interval or on an end,
requirePoint true/false). A grid InFine rejects (degenerate in floating point) is a row with the error text as its value,
which can never match QuantLib's grid: it fails the gate instead of disappearing.
"""
import numpy as np
import QuantLib as ql

NAME = "mesher"
SEED = 20261209
N_RANDOM = 30

# start, end, size, point, density, requirePoint: the configurations of InFine.QuantFinance.Numerics.Tests/Fdm1dMesherTests.cs
TEST_CONCENTRATING = [
    (0.0, 200.0, 11, 100.0, 0.1, True),
    (0.0, 200.0, 11, 100.0, 0.1, False),
    (0.0, 5.0, 15, 1.3, 0.05, True),
    (-3.0, 4.0, 13, 0.2, 0.3, True),
    (0.0, 10.0, 12, 2.0, 1.0, True),
    (0.0, 10.0, 12, 9.7, 0.01, True),
    (50.0, 400.0, 17, 100.0, 0.02, False),
    (0.0, 10.0, 12, 0.0, 0.1, True),  # point on the left end with requirePoint
]
TEST_UNIFORM = [(-1.5, 2.5, 9)]


def make_cases():
    rng = np.random.default_rng(SEED)
    cases = [dict(kind="uniform", start=s, end=e, size=n) for s, e, n in TEST_UNIFORM]
    cases += [dict(kind="concentrating", start=s, end=e, size=n, point=p, density=d, requirePoint=r)
              for s, e, n, p, d, r in TEST_CONCENTRATING]
    for i in range(N_RANDOM):
        start = float(round(rng.uniform(-50.0, 50.0), 3))
        end = float(round(start + rng.uniform(1.0, 500.0), 3))
        size = int(round(np.exp(rng.uniform(np.log(3), np.log(300)))))
        if i % 10 == 0:
            cases.append(dict(kind="uniform", start=start, end=end, size=size))
            continue
        where = rng.uniform()
        point = start if where < 0.1 else end if where < 0.2 else float(start + rng.uniform() * (end - start))
        density = float(np.exp(rng.uniform(np.log(0.02), np.log(2.0))))
        cases.append(dict(kind="concentrating", start=start, end=end, size=size, point=point, density=density,
                          requirePoint=bool(rng.uniform() < 0.5)))
    return cases


def quantlib_nodes(c):
    if c["kind"] == "uniform":
        return np.array(list(ql.Uniform1dMesher(c["start"], c["end"], c["size"]).locations()))
    m = ql.Concentrating1dMesher(c["start"], c["end"], c["size"], (c["point"], c["density"]), c["requirePoint"])
    return np.array(list(m.locations()))


def label(c):
    if c["kind"] == "uniform":
        return f"uniform [{c['start']:g}, {c['end']:g}] n={c['size']}"
    return (f"concentrating [{c['start']:g}, {c['end']:g}] n={c['size']} point={c['point']:.6g} density={c['density']:.4g} "
            f"require={str(c['requirePoint']).lower()}")


def run(h, rec):
    cases = make_cases()
    inf = h.run(NAME, {"cases": cases})
    for c, g in zip(cases, inf["grids"]):
        ql_nodes = quantlib_nodes(c)
        item = "Uniform1dMesher nodes" if c["kind"] == "uniform" else "Concentrating1dMesher nodes"
        if g["error"] is not None:
            rec.add(item, label(c), g["error"], f"{len(ql_nodes)} nodes")
            continue
        mine = np.array(g["locations"])
        if len(mine) != len(ql_nodes):
            rec.add(item, label(c), f"{len(mine)} nodes", f"{len(ql_nodes)} nodes")
            continue
        i = int(np.argmax(np.abs(mine - ql_nodes) / np.maximum(1.0, np.abs(ql_nodes))))
        rec.add(item, label(c), float(mine[i]), float(ql_nodes[i]),
                note=f"worst of {len(mine)} nodes (node {i}); QuantLib 1.44 {item.split()[0]}")
