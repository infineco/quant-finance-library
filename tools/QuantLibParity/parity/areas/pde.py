"""PDE: finite-difference engines (InFine.QuantFinance.Pde) vs QuantLib 1.44.

Everything is valued on 2025-01-02 with Actual/365 Fixed and flat curves, S = 100 and maturity ``days / 365``. QuantLib side:
``FdBlackScholesVanillaEngine(process, [dividends,] tGrid, xGrid, dampingSteps = 2)`` (Douglas scheme, which is
Crank-Nicolson in one dimension, default ``FdmBlackScholesMesher``) for the American, Bermudan and dividend cases;
``AnalyticBarrierEngine`` (an independent closed form) for the barriers; ``AnalyticHestonEngine`` and
``FdHestonVanillaEngine(model, tGrid, xGrid, vGrid, dampingSteps = 2, ModifiedCraigSneyd)`` for Heston.

These are comparisons of two discretisations, not of a closed form, so the rows use a documented tolerance (a row forced
``close`` carries the tolerance in its note; anything above it is a ``gap``) instead of the generic 1e-5. Each tolerance
is about 1.5 to 3 times the largest difference measured over the family (``TOL_*`` below), so it detects a regression of the
discretisation without being tighter than the two engines can agree:

* **Equal grids** (``American FD, equal grid``): both engines project on the exercise value after every step, which is only
  first order in time, with an error constant that differs between implementations (on a 2Y call at 100 steps the lot 2b
  author measured InFine -2.3e-2 and QuantLib -2.2e-2 against a 20001-step Leisen-Reimer tree). Measured differences on
  the cases below: up to 1.5e-4 of the price at 100 x 200 and 1e-5 at 800 x 800.
* **Richardson limits** (``American FD, Richardson limit``): 2 P(2n steps) - P(n steps) removes the first-order term of
  each (up to 2.6e-5 apart); both limits are also compared with a ``BinomialVanillaEngine`` Leisen-Reimer tree of 20001
  steps (second order in the number of steps, an independent method; 3.7e-5 apart at most).
* **Bermudan, dividends**: Crank-Nicolson restarted on the exercise or dividend dates, second order, so the two engines
  agree to 2e-5 (Bermudan) and 6e-5 (dividends) at 3200 x 1600.
* **Barriers**: continuous barrier, InFine FD (1600 x 1600) against the analytic Reiner-Rubinstein engine of QuantLib,
  at most 9e-6 apart.
* **Heston** (``FdHestonVanillaEngine``, modified Craig-Sneyd): European prices (100 steps x 400 spot x 100 variance
  nodes) against QuantLib's ``AnalyticHestonEngine``, 7 parameter sets (A-H, see ``HESTON``) including Feller violated (ratio 0.08 to 0.56),
  rho = -0.9 and rho > 0: differences 9e-5 to 1.2e-3 on a price of 2 to 21, and 9e-3 on the extreme set B (xi = 1,
  Feller ratio 0.08: the variance sits at 0 for a long time, the solution is not smooth there, and QuantLib's own FD engine
  is 1.2e-2 off the same analytic price). European and American prices against ``FdHestonVanillaEngine`` at the same grid
  (100 x 200 x 100: 2e-4 to 2e-3, both engines are 1e-3 off the analytic price there) and American Richardson
  limits at 200/400 steps x 400 x 100 nodes (up to 2.2e-3: the spatial error of each engine remains).

The two Heston engines do not share a mesh (QuantLib's variance mesh follows the CIR quantiles, InFine's is a sinh
concentration around 0 and v0), so equal-grid rows compare two discretisations; the tolerances are about 1.5 times the
largest difference measured on the family.

The whole area runs in about 45 seconds (the QuantLib Heston finite-difference runs dominate).
"""
import QuantLib as ql

NAME = "pde"

IDENTICAL, CLOSE, GAP = "identical", "close", "gap"

TODAY = ql.Date(2, 1, 2025)
DC = ql.Actual365Fixed()
CAL = ql.NullCalendar()
SPOT = 100.0
DAMPING = 2

# (type, strike, days, r, q, vol)
AMERICAN = [
    ("put", 100.0, 365, 0.05, 0.02, 0.20),
    ("put", 110.0, 182, 0.08, 0.00, 0.30),
    ("put", 90.0, 730, 0.03, 0.06, 0.25),
    ("call", 90.0, 730, 0.03, 0.06, 0.25),
]
EQUAL_GRIDS = [(100, 200), (800, 800)]  # (time steps, space nodes)
RICHARDSON = (1600, 3200, 1600)  # n, 2n steps on 1600 nodes
FINE = (3200, 1600)

BERMUDAN = [
    # type, strike, days, r, q, vol, exercise days
    ("put", 100.0, 365, 0.05, 0.02, 0.20, [91, 182, 273, 365]),
    ("put", 100.0, 365, 0.05, 0.02, 0.20, list(range(30, 361, 30)) + [365]),
    ("put", 110.0, 365, 0.08, 0.00, 0.30, [91, 182, 273, 365]),
    ("call", 90.0, 730, 0.03, 0.06, 0.25, [182, 365, 547, 730]),
]

THREE_DIVIDENDS = [(91, 2.0), (182, 1.5), (273, 1.0)]
ONE_DIVIDEND = [(182, 4.0)]
DIVIDENDS = [
    # label, exercise, type, strike, r, q, vol, dividends
    ("3 dividends 2.0/1.5/1.0", "european", "put", 100.0, 0.05, 0.02, 0.20, THREE_DIVIDENDS),
    ("3 dividends 2.0/1.5/1.0", "european", "call", 90.0, 0.05, 0.02, 0.20, THREE_DIVIDENDS),
    ("3 dividends 2.0/1.5/1.0", "american", "put", 100.0, 0.05, 0.02, 0.20, THREE_DIVIDENDS),
    ("3 dividends 2.0/1.5/1.0", "american", "call", 90.0, 0.05, 0.02, 0.20, THREE_DIVIDENDS),
    ("1 dividend 4.0", "european", "put", 100.0, 0.05, 0.00, 0.30, ONE_DIVIDEND),
    ("1 dividend 4.0", "european", "call", 100.0, 0.05, 0.00, 0.30, ONE_DIVIDEND),
    ("1 dividend 4.0", "american", "put", 100.0, 0.05, 0.00, 0.30, ONE_DIVIDEND),
    ("1 dividend 4.0", "american", "call", 100.0, 0.05, 0.00, 0.30, ONE_DIVIDEND),
]

# (barrier type, barrier, strike, rebate) for each of call and put: S=100, T=1, r=5%, q=2%, vol=25%
BARRIERS = [("DownOut", 90.0, 95.0, 3.0), ("DownIn", 90.0, 105.0, 0.0), ("UpOut", 115.0, 105.0, 0.0), ("UpIn", 115.0, 95.0, 3.0)]
BARRIER_GRID = (1600, 1600)

# Heston: (v0, kappa, theta, xi, rho, strike, days, r, q), S = 100. Feller ratio 2 kappa theta / xi^2 in the comment.
HESTON = {
    "A": (0.04, 2.0, 0.04, 0.30, -0.7, 100.0, 365, 0.03, 0.01),   # 1.8
    "B": (0.04, 1.0, 0.04, 1.00, -0.5, 100.0, 365, 0.03, 0.01),   # 0.08, Feller violated by a lot
    "C": (0.09, 1.5, 0.06, 0.60, -0.9, 90.0, 730, 0.02, 0.00),    # 0.5, rho = -0.9
    "D": (0.04, 1.5, 0.05, 0.40, 0.5, 110.0, 91, 0.03, 0.01),     # 0.94, positive correlation, 3 months
    "F": (0.04, 1.0, 0.04, 0.50, -0.6, 100.0, 365, 0.03, 0.01),   # 0.32
    "G": (0.01, 2.0, 0.09, 0.80, -0.7, 95.0, 182, 0.03, 0.00),    # 0.56, v0 far below theta
    "H": (0.04, 2.0, 0.04, 0.30, -0.7, 90.0, 365, 0.01, 0.06),    # 1.8, q > r: early exercise of the call has value
}
HESTON_EUROPEAN_GRID = (100, 400, 100)   # time steps, spot nodes, variance nodes
HESTON_EQUAL_GRID = (100, 200, 100)
HESTON_LIMIT = (200, 400, 400, 100)      # n, 2n steps, spot nodes, variance nodes
HESTON_AMERICAN = [("A", "put"), ("H", "call"), ("C", "put"), ("F", "put"), ("D", "put"), ("G", "put")]

# Tolerances (see the module docstring); all on the price of a 100 notional option (prices 0.1 to 16).
TOL_AMERICAN_REL = {(100, 200): 5e-4, (800, 800): 3e-5}
TOL_LIMIT_ABS = 5e-5
TOL_TREE_ABS = 1e-4
TOL_BERMUDAN_ABS = 5e-5
TOL_DIVIDEND_ABS = 1.5e-4
TOL_BARRIER_ABS = 3e-5
TOL_HESTON_ANALYTIC = dict(A=5e-4, B=1.4e-2, C=1.5e-3, D=1.5e-4, F=2e-3, G=1e-3, H=5e-4)
TOL_HESTON_EQUAL = {"european": dict(A=2.5e-3, B=1.8e-2, C=7e-3, D=2.2e-3, F=3e-3, G=2.1e-3, H=3e-3),
                    "american": dict(A=1e-3, B=1e-3, C=1e-3, D=1e-3, F=1e-3, G=1e-3, H=1e-3)}
TOL_HESTON_LIMIT = 3e-3


def process(r, q, vol):
    return ql.BlackScholesMertonProcess(
        ql.QuoteHandle(ql.SimpleQuote(SPOT)),
        ql.YieldTermStructureHandle(ql.FlatForward(TODAY, q, DC)),
        ql.YieldTermStructureHandle(ql.FlatForward(TODAY, r, DC)),
        ql.BlackVolTermStructureHandle(ql.BlackConstantVol(TODAY, CAL, vol, DC)))


def ql_type(t):
    return ql.Option.Call if t == "call" else ql.Option.Put


def ql_vanilla(exercise, t, strike, days, r, q, vol, steps, nodes, dividends=None, exercise_days=None):
    maturity = TODAY + days
    if exercise == "american":
        ex = ql.AmericanExercise(TODAY, maturity)
    elif exercise == "bermudan":
        ex = ql.BermudanExercise([TODAY + d for d in exercise_days])
    else:
        ex = ql.EuropeanExercise(maturity)
    option = ql.VanillaOption(ql.PlainVanillaPayoff(ql_type(t), strike), ex)
    if dividends:
        schedule = ql.DividendSchedule([ql.FixedDividend(amount, TODAY + d) for d, amount in dividends])
        engine = ql.FdBlackScholesVanillaEngine(process(r, q, vol), schedule, steps, nodes, DAMPING, ql.FdmSchemeDesc.Douglas(),
                                                False, -1.0, ql.FdBlackScholesVanillaEngine.Spot)
    else:
        engine = ql.FdBlackScholesVanillaEngine(process(r, q, vol), steps, nodes, DAMPING)
    option.setPricingEngine(engine)
    return option.NPV()


def ql_tree(t, strike, days, r, q, vol, steps=20001):
    option = ql.VanillaOption(ql.PlainVanillaPayoff(ql_type(t), strike), ql.AmericanExercise(TODAY, TODAY + days))
    option.setPricingEngine(ql.BinomialVanillaEngine(process(r, q, vol), "lr", steps))
    return option.NPV()


def ql_barrier(kind, t, strike, barrier, rebate, days, r, q, vol):
    option = ql.BarrierOption(getattr(ql.Barrier, kind), barrier, rebate, ql.PlainVanillaPayoff(ql_type(t), strike),
                              ql.EuropeanExercise(TODAY + days))
    option.setPricingEngine(ql.AnalyticBarrierEngine(process(r, q, vol)))
    return option.NPV()


def ql_heston_model(v0, kappa, theta, xi, rho, r, q):
    rates = ql.YieldTermStructureHandle(ql.FlatForward(TODAY, r, DC))
    yields = ql.YieldTermStructureHandle(ql.FlatForward(TODAY, q, DC))
    return ql.HestonModel(ql.HestonProcess(rates, yields, ql.QuoteHandle(ql.SimpleQuote(SPOT)), v0, kappa, theta, xi, rho))


def ql_heston(name, exercise, t, grid, engine="fd"):
    v0, kappa, theta, xi, rho, K, days, r, q = HESTON[name]
    model = ql_heston_model(v0, kappa, theta, xi, rho, r, q)
    ex = ql.AmericanExercise(TODAY, TODAY + days) if exercise == "american" else ql.EuropeanExercise(TODAY + days)
    option = ql.VanillaOption(ql.PlainVanillaPayoff(ql_type(t), K), ex)
    if engine == "analytic":
        option.setPricingEngine(ql.AnalyticHestonEngine(model, 1e-12, 100000))
    else:
        steps, nodes, variance_nodes = grid
        option.setPricingEngine(ql.FdHestonVanillaEngine(model, steps, nodes, variance_nodes, DAMPING,
                                                         ql.FdmSchemeDesc.ModifiedCraigSneyd()))
    return option.NPV()


def grade(value, reference, tolerance, relative=False):
    """identical / close (within the documented tolerance) / gap; ``tolerance`` is absolute or a fraction of the reference."""
    diff = abs(value - reference)
    if diff <= 1e-9 * max(abs(reference), 1e-300) or diff <= 1e-12:
        return IDENTICAL
    return CLOSE if diff <= tolerance * (abs(reference) if relative else 1.0) else GAP


class Runs:
    """The InFine cases of the area, run in one harness call; ``add`` returns the index of the result."""

    def __init__(self):
        self.cases = []

    def add(self, **case):
        self.cases.append(case)
        return len(self.cases) - 1


def run(h, rec):
    ql.Settings.instance().evaluationDate = TODAY  # global state: other areas set their own
    runs = Runs()
    plan = []  # closures reading InFine values once the harness has run

    def vanilla(exercise, t, strike, days, r, q, vol, steps, nodes, dividends=None, exercise_days=None):
        case = dict(kind="vanilla", exercise=exercise, type=t, strike=strike, days=days, spot=SPOT, r=r, q=q, vol=vol,
                    steps=steps, nodes=nodes)
        if dividends:
            case["dividends"] = dividends
        if exercise_days:
            case["exerciseDays"] = exercise_days
        return runs.add(**case)

    # ------------------------------------------------------------------ American, equal grids and Richardson limit
    for t, K, days, r, q, vol in AMERICAN:
        label = f"{t} K={K:g} {days}d r={r:g} q={q:g} vol={vol:g}"
        for steps, nodes in EQUAL_GRIDS:
            i = vanilla("american", t, K, days, r, q, vol, steps, nodes)
            plan.append(("equal", label, steps, nodes, i, (t, K, days, r, q, vol)))
        n, m, nodes = RICHARDSON
        i1, i2 = vanilla("american", t, K, days, r, q, vol, n, nodes), vanilla("american", t, K, days, r, q, vol, m, nodes)
        plan.append(("limit", label, n, nodes, (i1, i2), (t, K, days, r, q, vol)))

    # ------------------------------------------------------------------ Bermudan
    for t, K, days, r, q, vol, exd in BERMUDAN:
        label = f"{t} K={K:g} {days}d r={r:g} q={q:g} vol={vol:g}, {len(exd)} dates"
        i = vanilla("bermudan", t, K, days, r, q, vol, FINE[0], FINE[1], exercise_days=exd)
        plan.append(("bermudan", label, FINE[0], FINE[1], i, (t, K, days, r, q, vol, exd)))

    # ------------------------------------------------------------------ discrete dividends
    for name, exercise, t, K, r, q, vol, divs in DIVIDENDS:
        label = f"{exercise} {t} K={K:g} 365d r={r:g} q={q:g} vol={vol:g}, {name}"
        if exercise == "european":
            i = vanilla("european", t, K, 365, r, q, vol, FINE[0], FINE[1], dividends=divs)
            plan.append(("dividend", label, FINE[0], FINE[1], i, (exercise, t, K, 365, r, q, vol, divs)))
        else:
            n, m, nodes = RICHARDSON
            i1 = vanilla("american", t, K, 365, r, q, vol, n, nodes, dividends=divs)
            i2 = vanilla("american", t, K, 365, r, q, vol, m, nodes, dividends=divs)
            plan.append(("dividend-limit", label, n, nodes, (i1, i2), (exercise, t, K, 365, r, q, vol, divs)))

    # ------------------------------------------------------------------ continuous barriers
    for t in ("call", "put"):
        for kind, H, K, reb in BARRIERS:
            i = runs.add(kind="barrier", type=t, barrierType=kind, barrier=H, strike=K, rebate=reb, days=365, spot=SPOT,
                         r=0.05, q=0.02, vol=0.25, steps=BARRIER_GRID[0], nodes=BARRIER_GRID[1])
            plan.append(("barrier", f"{t} {kind} H={H:g} K={K:g} rebate={reb:g}", BARRIER_GRID[0], BARRIER_GRID[1], i,
                         (kind, t, K, H, reb)))

    # ------------------------------------------------------------------ Heston
    def heston(name, exercise, t, steps, nodes, variance_nodes):
        v0, kappa, theta, xi, rho, K, days, r, q = HESTON[name]
        return runs.add(kind="heston", exercise=exercise, type=t, strike=K, days=days, spot=SPOT, r=r, q=q, v0=v0, kappa=kappa,
                        theta=theta, xi=xi, rho=rho, steps=steps, nodes=nodes, varianceNodes=variance_nodes)

    for name in HESTON:
        for t in ("call", "put"):
            plan.append(("heston-analytic", name, t, HESTON_EUROPEAN_GRID, heston(name, "european", t, *HESTON_EUROPEAN_GRID), None))
            plan.append(("heston-equal", name, t, HESTON_EQUAL_GRID, heston(name, "european", t, *HESTON_EQUAL_GRID), "european"))
    for name, t in HESTON_AMERICAN:
        plan.append(("heston-equal", name, t, HESTON_EQUAL_GRID, heston(name, "american", t, *HESTON_EQUAL_GRID), "american"))
        n, m, nodes, variance_nodes = HESTON_LIMIT
        plan.append(("heston-limit", name, t, HESTON_LIMIT,
                     (heston(name, "american", t, n, nodes, variance_nodes), heston(name, "american", t, m, nodes, variance_nodes)), None))

    prices = h.run(NAME, {"cases": runs.cases})["prices"]

    for entry in plan:
        family, label, steps, nodes, index, args = entry
        if family.startswith("heston"):
            heston_rows(rec, family, label, steps, nodes, index, args, prices)
            continue
        if family == "equal":
            t, K, days, r, q, vol = args
            ours = prices[index]
            theirs = ql_vanilla("american", t, K, days, r, q, vol, steps, nodes)
            tol = TOL_AMERICAN_REL[(steps, nodes)]
            rec.add("American FD, equal grid", f"{label}, {steps} steps x {nodes} nodes", ours, theirs,
                    f"QuantLib 1.44 FdBlackScholesVanillaEngine(tGrid={steps}, xGrid={nodes}, damping=2); both are O(dt) from the "
                    f"exercise projection with different constants; tolerance {tol:g} relative",
                    status=grade(ours, theirs, tol, relative=True))
        elif family in ("limit", "dividend-limit"):
            i1, i2 = index
            if family == "limit":
                t, K, days, r, q, vol = args
                divs, exercise = None, "american"
            else:
                exercise, t, K, days, r, q, vol, divs = args
            ours = 2.0 * prices[i2] - prices[i1]
            n = steps
            theirs = 2.0 * ql_vanilla("american", t, K, days, r, q, vol, 2 * n, nodes, dividends=divs) \
                - ql_vanilla("american", t, K, days, r, q, vol, n, nodes, dividends=divs)
            item = "American FD, Richardson limit" if family == "limit" else "American FD with dividends, Richardson limit"
            rec.add(item, f"{label}, 2 P({2 * n}) - P({n}) on {nodes} nodes", ours, theirs,
                    f"limit of each engine, QuantLib 1.44 FdBlackScholesVanillaEngine(damping=2); tolerance {TOL_LIMIT_ABS:g} absolute",
                    status=grade(ours, theirs, TOL_LIMIT_ABS))
            if family == "limit":
                tree = ql_tree(t, K, days, r, q, vol)
                rec.add("American FD limit vs Leisen-Reimer tree", f"{label}", ours, tree,
                        f"ql.BinomialVanillaEngine(process, 'lr', 20001) is the reference; QuantLib's own limit differs from it by "
                        f"{theirs - tree:+.2e}; tolerance {TOL_TREE_ABS:g} absolute (the tree's own error is of that order)",
                        status=grade(ours, tree, TOL_TREE_ABS))
        elif family == "bermudan":
            t, K, days, r, q, vol, exd = args
            ours = prices[index]
            theirs = ql_vanilla("bermudan", t, K, days, r, q, vol, steps, nodes, exercise_days=exd)
            rec.add("Bermudan FD", f"{label}, {steps} steps x {nodes} nodes", ours, theirs,
                    f"QuantLib 1.44 FdBlackScholesVanillaEngine(damping=2) with BermudanExercise; tolerance {TOL_BERMUDAN_ABS:g} absolute",
                    status=grade(ours, theirs, TOL_BERMUDAN_ABS))
        elif family == "dividend":
            exercise, t, K, days, r, q, vol, divs = args
            ours = prices[index]
            theirs = ql_vanilla(exercise, t, K, days, r, q, vol, steps, nodes, dividends=divs)
            rec.add("European FD with dividends", f"{label}, {steps} steps x {nodes} nodes", ours, theirs,
                    f"QuantLib 1.44 FdBlackScholesVanillaEngine(DividendSchedule of FixedDividend, Douglas, Spot model, damping=2); "
                    f"tolerance {TOL_DIVIDEND_ABS:g} absolute",
                    status=grade(ours, theirs, TOL_DIVIDEND_ABS))
        elif family == "barrier":
            kind, t, K, H, reb = args
            ours = prices[index]
            theirs = ql_barrier(kind, t, K, H, reb, 365, 0.05, 0.02, 0.25)
            rec.add("Continuous barrier FD vs analytic", f"{label}, {steps} steps x {nodes} nodes", ours, theirs,
                    f"QuantLib 1.44 AnalyticBarrierEngine (Reiner-Rubinstein, independent closed form); "
                    f"tolerance {TOL_BARRIER_ABS:g} absolute",
                    status=grade(ours, theirs, TOL_BARRIER_ABS))


def heston_label(name, t, exercise):
    v0, kappa, theta, xi, rho, K, days, r, q = HESTON[name]
    return (f"{exercise} {t} K={K:g} {days}d, v0={v0:g} kappa={kappa:g} theta={theta:g} xi={xi:g} rho={rho:g} "
            f"(Feller ratio {2 * kappa * theta / xi ** 2:.2f}), r={r:g} q={q:g}")


def heston_rows(rec, family, name, t, grid, index, exercise, prices):
    """``family`` is heston-analytic (European vs AnalyticHestonEngine), heston-equal (vs QuantLib FD at the same grid) or
    heston-limit (American Richardson limits)."""
    if family == "heston-analytic":
        ours = prices[index]
        theirs = ql_heston(name, "european", t, None, engine="analytic")
        tol = TOL_HESTON_ANALYTIC[name]
        rec.add("Heston FD European vs QuantLib analytic", f"{heston_label(name, t, 'european')}, {grid[0]} x {grid[1]} x {grid[2]}",
                ours, theirs,
                f"QuantLib 1.44 AnalyticHestonEngine (Gauss-Lobatto 1e-12), independent of any grid; InFine FdHestonVanillaEngine "
                f"modified Craig-Sneyd, {grid[0]} steps, {grid[1]} spot nodes, {grid[2]} variance nodes; tolerance {tol:g} absolute",
                status=grade(ours, theirs, tol))
    elif family == "heston-equal":
        ours = prices[index]
        theirs = ql_heston(name, exercise, t, grid)
        tol = TOL_HESTON_EQUAL[exercise][name]
        rec.add(f"Heston FD {exercise} vs QuantLib FD, equal grid",
                f"{heston_label(name, t, exercise)}, {grid[0]} x {grid[1]} x {grid[2]}", ours, theirs,
                f"QuantLib 1.44 FdHestonVanillaEngine(tGrid, xGrid, vGrid, damping=2, ModifiedCraigSneyd) at the same sizes; the "
                f"meshes differ (QuantLib's variance mesh follows the CIR quantiles), so this is a comparison of two "
                f"discretisations; tolerance {tol:g} absolute",
                status=grade(ours, theirs, tol))
    else:
        n, m, nodes, variance_nodes = grid
        i1, i2 = index
        ours = 2.0 * prices[i2] - prices[i1]
        theirs = 2.0 * ql_heston(name, "american", t, (m, nodes, variance_nodes)) - ql_heston(name, "american", t, (n, nodes, variance_nodes))
        tol = TOL_HESTON_LIMIT
        rec.add("Heston FD American vs QuantLib FD, Richardson limit",
                f"{heston_label(name, t, 'american')}, 2 P({m}) - P({n}) on {nodes} x {variance_nodes}", ours, theirs,
                f"time-Richardson limit of each engine at {nodes} spot x {variance_nodes} variance nodes (QuantLib 1.44 "
                f"FdHestonVanillaEngine, damping=2, ModifiedCraigSneyd); the spatial error of each remains; tolerance {tol:g} absolute",
                status=grade(ours, theirs, tol))
