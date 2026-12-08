"""Volatility (SVI), Random (Sobol, Brownian bridge), Numerics (linear algebra, interpolation, optimisers), Risk statistics and
TimeSeries distributions vs QuantLib. Inputs are generated here from a fixed seed (nothing is committed)."""
import math

import numpy as np
import QuantLib as ql

from ..core import CLOSE, GAP, IDENTICAL

NAME = "misc"
SEED = 20261208


def make_inputs():
    rng = np.random.default_rng(SEED)
    inp = {}
    inp["pnl1000"] = list(rng.standard_t(4, 1000) * 1e4)
    inp["pnl250"] = list(rng.normal(50.0, 1e3, 250))
    with np.errstate(all="ignore"):  # some macOS BLAS builds raise spurious FP flags inside matmul; results are finite
        inp["returns"] = rng.multivariate_normal(
            [0.0005, 0.0003, 0.0, 0.0002],
            [[4e-4, 1e-4, 5e-5, 0], [1e-4, 2.25e-4, 3e-5, 1e-5], [5e-5, 3e-5, 1e-4, 2e-5], [0, 1e-5, 2e-5, 9e-5]], 500).tolist()
    inp["spd"] = [[4, 2, 0.6, 0.2, 0.1], [2, 5, 1.2, 0.4, 0.3], [0.6, 1.2, 3, 0.5, 0.2], [0.2, 0.4, 0.5, 2, 0.7],
                  [0.1, 0.3, 0.2, 0.7, 1.5]]
    inp["badcorr"] = [[1, 0.9, 0.7, -0.3], [0.9, 1, 0.95, 0.2], [0.7, 0.95, 1, 0.6], [-0.3, 0.2, 0.6, 1]]
    inp["xs"] = [0.25, 0.5, 1, 2, 3, 5, 7, 10, 20, 30]
    inp["ys_mono"] = [0.010, 0.012, 0.015, 0.019, 0.022, 0.026, 0.028, 0.030, 0.031, 0.0315]
    inp["ys_wavy"] = [0.02, 0.025, 0.018, 0.03, 0.029, 0.015, 0.04, 0.041, 0.02, 0.03]
    inp["xq"] = [0.3, 0.75, 1.5, 2.5, 4, 6, 8.5, 15, 25, 29.9]
    inp["svi"] = dict(a=0.02, b=0.4, rho=-0.35, m=0.05, sigma=0.25, t=548 / 365, forward=102.0,
                      strikes=[50, 60, 70, 80, 90, 100, 110, 120, 140, 160, 200])
    inp["bridge_times"] = [0.1, 0.25, 0.3, 0.6, 1.0, 1.1, 1.7, 2.0, 2.5]
    inp["bridge_z"] = list(rng.standard_normal(9))
    inp["t_points"] = [-3.5, -2.0, -0.7, 0.0, 0.4, 1.3, 2.5, 4.0]
    inp["t_dofs"] = [1, 2, 3, 5, 10, 30]
    inp["chi_points"] = [0.01, 0.2, 1.0, 2.7055, 3.8415, 6.6349, 15.0]
    inp["loggamma_points"] = [0.3, 1.0, 2.5, 7.0, 15.5, 120.0]
    inp["confidences"] = [0.9, 0.95, 0.975, 0.99]
    return inp


def maxrel(a, b):
    """The (a, b) pair of the worst element of two arrays (largest absolute difference)."""
    a, b = np.asarray(a, float), np.asarray(b, float)
    i = np.argmax(np.abs(a - b))
    return float(a.flat[i]), float(b.flat[i])


def run(h, rec):
    inp = make_inputs()
    inf = h.run(NAME, inp)

    # ---------------- Sobol ----------------
    rsg = ql.SobolRsg(50, 0, ql.SobolRsg.JoeKuoD6)
    qs = np.array([list(rsg.nextInt32Sequence()) for _ in range(1024)], dtype=np.uint64)
    mine = np.array(inf["sobol_int_50x1024"], dtype=np.uint64)
    mism = int((qs != mine).sum())
    rec.add("Sobol Joe-Kuo D6 (32-bit integers)", "dims 1-50, points 1..1024", f"{mism} mismatches / {qs.size}", f"0 mismatches / {qs.size}",
            note="QuantLib SobolRsg(JoeKuoD6) skips the origin: QuantLib draw j = InFine index j+1 (point 0 = origin).",
            status=IDENTICAL if mism == 0 else GAP)
    rsg = ql.SobolRsg(1111, 0, ql.SobolRsg.JoeKuoD6)
    qall = np.array([list(rsg.nextInt32Sequence()) for _ in range(256)], dtype=np.uint64)
    m1110 = int((qall[:, 1110] != np.array(inf["sobol_int_dim1110"], dtype=np.uint64)).sum())
    gen = np.array(inf["sobol_gen_1111x64"], dtype=np.uint64)
    mgen = int((qall[:64, :] != gen).sum())
    rec.add("Sobol Joe-Kuo D6 (32-bit integers)", "dim 1111 (InFine maximum), points 1..256", f"{m1110} mismatches", "0 mismatches",
            status=IDENTICAL if m1110 == 0 else GAP)
    rec.add("SobolGenerator (incremental Gray-code walk)", "1111 dims x 64 points", f"{mgen} mismatches / {gen.size}",
            f"0 mismatches / {gen.size}", status=IDENTICAL if mgen == 0 else GAP)
    rsg = ql.SobolRsg(5, 0, ql.SobolRsg.JoeKuoD6)
    qu = np.array([list(rsg.nextSequence().value()) for _ in range(64)])
    a, b = maxrel(inf["sobol_unif_5x64"], qu)
    rec.add("Sobol uniforms x*2^-32", "5 dims x 64 points (worst point)", a, b)
    g = ql.InvCumulativeSobolGaussianRsg(ql.SobolRsg(5, 0, ql.SobolRsg.JoeKuoD6))
    qg = np.array([list(g.nextSequence().value()) for _ in range(64)])
    ig = np.array(inf["sobol_gauss_5x64"])
    a, b = maxrel(ig, qg)
    # reproduce InFine's convention with QuantLib's inverse normal to isolate the cause
    icn = ql.InverseCumulativeNormal()
    qg_shift = np.array([[icn((x + 0.5) * 2.0 ** -32) for x in row] for row in mine[:64, :5].astype(float)])
    a2, b2 = maxrel(ig, qg_shift)
    rec.add("Sobol Gaussians (inversion)", "5 dims x 64 points, vs InvCumulativeSobolGaussianRsg", a, b,
            note=f"InFine inverts at the cell centre (x+0.5)*2^-32 with AS241; QuantLib inverts x*2^-32 (Acklam). With the same "
                 f"+0.5 shift applied on the QuantLib side the max difference is {abs(a2 - b2):.2e} (= AS241 vs Acklam).")
    rec.add("Normal inverse AS241 vs Acklam (QuantLib)", "64x5 shifted Sobol points", a2, b2,
            note="Same uniform on both sides; only the approximation of Phi^-1 differs.")

    # ---------------- Brownian bridge ----------------
    times, z = inp["bridge_times"], inp["bridge_z"]
    qb = ql.BrownianBridge(times)
    qinc = np.array(qb.transform(z))
    for k, qv in [("bridgeIndex", qb.bridgeIndex()), ("leftIndex", qb.leftIndex()), ("rightIndex", qb.rightIndex())]:
        same = list(qv) == list(inf["bb_" + k])
        rec.add("Brownian bridge: construction order", k, str(inf["bb_" + k]), str(list(qv)),
                "" if same else "Representation only: InFine encodes the origin W(0)=0 as index -1, QuantLib as 0 with a zero "
                                "weight (and rightIndex of the first step -1 vs 0, unused). Weights, standard deviations and "
                                "paths are identical.", status=IDENTICAL if same else GAP)
    for k, qv in [("leftWeight", qb.leftWeight()), ("rightWeight", qb.rightWeight()), ("stdDev", qb.stdDeviation())]:
        a, b = maxrel(inf["bb_" + k], list(qv))
        rec.add("Brownian bridge: weights", k + " (worst element)", a, b)
    a, b = maxrel(inf["bb_increments"], qinc)
    rec.add("Brownian bridge: normalised increments", "9 irregular dates, same z", a, b)
    dt = np.diff([0.0] + times)
    qpath = np.cumsum(qinc * np.sqrt(dt))
    a, b = maxrel(inf["bb_path"], qpath)
    rec.add("Brownian bridge: path W(t_i)", "9 irregular dates", a, b)

    # ---------------- Linear algebra ----------------
    spd = inp["spd"]
    L = ql.CholeskyDecomposition(ql.Matrix(spd))
    qL = np.array([[L[i][j] for j in range(5)] for i in range(5)])
    a, b = maxrel(inf["chol_L"], qL)
    rec.add("Cholesky", "SPD 5x5 (worst element of L)", a, b)
    sd = ql.SymmetricSchurDecomposition(ql.Matrix(spd))
    qval = np.array(list(sd.eigenvalues()))
    V = sd.eigenvectors()
    qvec = np.array([[V[i][j] for j in range(5)] for i in range(5)])
    order = np.argsort(qval)
    qval = qval[order]
    qvec = qvec[:, order]
    ivec = np.array(inf["eig_vectors"])
    qvec = qvec * np.sign(np.sum(qvec * ivec, axis=0))  # align signs
    a, b = maxrel(inf["eig_values"], qval)
    rec.add("Symmetric eigenvalues (Jacobi vs Schur)", "SPD 5x5 (worst value)", a, b,
            note="InFine sorts ascending, QuantLib descending: compared after sorting.")
    a, b = maxrel(ivec, qvec)
    rec.add("Symmetric eigenvectors", "SPD 5x5 (worst component, signs aligned)", a, b)
    S = ql.pseudoSqrt(ql.Matrix(inp["badcorr"]), ql.SalvagingAlgorithm.Higham)
    Sn = np.array([[S[i][j] for j in range(4)] for i in range(4)])
    qC = Sn @ Sn.T
    # independent high-precision Higham (Dykstra) as arbiter
    A = np.array(inp["badcorr"])
    Y = A.copy()
    dS = np.zeros_like(A)
    for _ in range(20000):
        Rk = Y - dS
        w_, v_ = np.linalg.eigh(Rk)
        X = (v_ * np.maximum(w_, 0)) @ v_.T
        dS = X - Rk
        Yn = X.copy()
        np.fill_diagonal(Yn, 1.0)
        if np.linalg.norm(Yn - Y) < 1e-15:
            Y = Yn
            break
        Y = Yn
    iC = np.array(inf["nearcorr"])
    a, b = maxrel(iC, qC)
    a3, b3 = maxrel(iC, Y)
    rec.add("Nearest correlation matrix (Higham)", "4x4 non-PSD, vs pseudoSqrt(Higham)*transpose", a, b,
            status=CLOSE if abs(a - b) < 1e-4 else None,
            note=f"QuantLib stops Higham at tolerance 1e-6 / 40 iterations (and renormalises); vs converged numpy Dykstra (1e-15): "
                 f"InFine differs by {abs(a3 - b3):.1e}. Frobenius distance to A: InFine {np.linalg.norm(iC - A):.10f}, "
                 f"QuantLib {np.linalg.norm(qC - A):.10f}, reference {np.linalg.norm(Y - A):.10f}.")
    rec.add("Nearest correlation matrix (Higham)", "4x4 non-PSD, vs converged numpy Dykstra (arbiter)", a3, b3)

    # ---------------- Interpolation ----------------
    xs, xq = inp["xs"], inp["xq"]
    for key, label in [("ys_mono", "monotone data"), ("ys_wavy", "non-monotone data")]:
        ys = inp[key]
        lin = ql.LinearInterpolation(xs, ys)
        a, b = maxrel(inf["lin_" + key], [lin(x) for x in xq])
        rec.add("Linear interpolation", label, a, b)
        par = ql.Parabolic(ql.Array(xs), ql.Array(ys))
        a, b = maxrel(inf["bessel_" + key], [par(x) for x in xq])
        rec.add("Cubic Hermite, Bessel slopes = QuantLib Parabolic", label + " (value)", a, b)
        a, b = maxrel(inf["bessel_d_" + key], [par.derivative(x) for x in xq])
        rec.add("Cubic Hermite, Bessel slopes = QuantLib Parabolic", label + " (derivative)", a, b)
        mp = ql.MonotonicParabolic(ql.Array(xs), ql.Array(ys))
        a, b = maxrel(inf["mono_" + key], [mp(x) for x in xq])
        rec.add("Monotone cubic Hermite (Bessel + Hyman) vs QuantLib MonotonicParabolic", label, a, b)

    # ---------------- Optimisers ----------------
    opt = ql.Optimizer()
    ec = ql.EndCriteria(10000, 1000, 1e-15, 1e-15, 1e-15)
    qb_ = list(opt.solve(lambda x: 100 * (x[1] - x[0] ** 2) ** 2 + (1 - x[0]) ** 2, ql.NoConstraint(), ql.BFGS(), ec,
                         ql.Array([-1.2, 1.0])))
    a, b = maxrel(inf["bfgs_rosen"], qb_)
    rec.add("BFGS", "Rosenbrock from (-1.2, 1): argmin (worst coordinate)", a, b,
            note="Both converge to (1,1); the difference measures the stopping tolerance.")
    a, b = maxrel(inf["lm_rosen"], qb_)
    rec.add("Levenberg-Marquardt (InFine) vs BFGS (QuantLib)", "Rosenbrock residuals [10(y-x^2), 1-x]: argmin", a, b,
            note="ql.Optimizer in Python does not support LevenbergMarquardt ('Not implemented'): QuantLib reference = BFGS on "
                 "the same cost function.")
    fx, fy = np.array(inf["fit_x"]), np.array(inf["fit_y"])

    def cost(p):
        return 0.5 * float(np.sum((p[0] * np.exp(-p[1] * fx) + p[2] - fy) ** 2))

    qfit = list(opt.solve(cost, ql.NoConstraint(), ql.BFGS(), ec, ql.Array([1.0, 0.3, 0.0])))
    qsim = list(opt.solve(cost, ql.NoConstraint(), ql.Simplex(0.1), ec, ql.Array([1.0, 0.3, 0.0])))
    a, b = maxrel(inf["lm_expfit"], qfit)
    rec.add("Levenberg-Marquardt (InFine) vs BFGS (QuantLib)", "least squares y=a*e^(-bx)+c, 30 points (worst parameter)", a, b,
            note=f"Cost 0.5*sum r^2: InFine {inf['lm_expfit_cost']:.12e}, QuantLib BFGS {cost(qfit):.12e}, "
                 f"QuantLib Simplex {cost(qsim):.12e}.")
    rec.add("Levenberg-Marquardt (InFine) vs BFGS (QuantLib)", "exponential least squares: cost at the minimum",
            inf["lm_expfit_cost"], cost(qfit))

    # ---------------- SVI ----------------
    sv = inp["svi"]
    t, F = sv["t"], sv["forward"]
    sec = ql.SviSmileSection(t, F, [sv["a"], sv["b"], sv["sigma"], sv["rho"], sv["m"]])
    a, b = maxrel(inf["svi_vol"], [sec.volatility(K) for K in sv["strikes"]])
    rec.add("Raw SVI: implied volatility", "11 strikes 50..200, T=1.5y (worst strike)", a, b,
            note="QuantLib orders the parameters (a, b, sigma, rho, m); InFine (a, b, rho, m, sigma).")
    a, b = maxrel(inf["svi_w"], [sec.variance(K) for K in sv["strikes"]])
    rec.add("Raw SVI: total variance w(k)", "11 strikes", a, b)
    today = ql.Date(8, 12, 2026)
    ql.Settings.instance().evaluationDate = today
    expiry = today + 548
    atm = float(np.interp(math.log(F), np.log(sv["strikes"]), inf["svi_quotes"]))
    fitsec = ql.SviInterpolatedSmileSection(expiry, F, sv["strikes"], False, atm, inf["svi_quotes"],
                                            0.03, 0.3, 0.2, -0.2, 0.0, False, False, False, False, False, False,
                                            ql.EndCriteria(20000, 2000, 1e-14, 1e-14, 1e-14), ql.LevenbergMarquardt(),
                                            ql.Actual365Fixed())
    qfv = [fitsec.volatility(K) for K in sv["strikes"]]
    a, b = maxrel(inf["svi_fit_vol"], qfv)
    ifv, qq = np.array(inf["svi_fit_vol"]), np.array(inf["svi_quotes"])
    rec.add("SVI slice calibration", "11 noisy quotes (+-0.2 vol pt), fitted vols (worst strike)", a, b,
            note=f"InFine: LM on total variance (quasi-explicit method); QuantLib: SviInterpolatedSmileSection (LM, not vega "
                 f"weighted). Vol RMSE vs quotes: InFine {np.sqrt(np.mean((ifv - qq) ** 2)):.3e}, "
                 f"QuantLib {np.sqrt(np.mean((np.array(qfv) - qq) ** 2)):.3e}. The criterion differs (w vs sigma).",
            status=CLOSE if abs(a - b) < 5e-4 else None)

    # ---------------- Distributions ----------------
    worst = (0, 0, 0)
    for i, d in enumerate(inp["t_dofs"]):
        c = ql.CumulativeStudentDistribution(int(d))
        for j, x in enumerate(inp["t_points"]):
            iv, qv = inf["student_cdf"][i][j], c(x)
            if abs(iv - qv) >= abs(worst[0] - worst[1]):
                worst = (iv, qv, f"nu={d}, t={x}")
    rec.add("Student-t CDF", f"nu in {{1,2,3,5,10,30}} x 8 points (worst: {worst[2]})", worst[0], worst[1])
    for key, df, fn in [("chi1_cdf", 1, lambda c, x: c(x)), ("chi1_sf", 1, lambda c, x: 1 - c(x)), ("chi2_sf", 2, lambda c, x: 1 - c(x))]:
        c = ql.CumulativeChiSquareDistribution(df)
        a, b = maxrel(inf[key], [fn(c, x) for x in inp["chi_points"]])
        rec.add("Chi-squared " + {"chi1_cdf": "nu=1 CDF", "chi1_sf": "nu=1 survival", "chi2_sf": "nu=2 survival"}[key],
                "7 points 0.01..15 (worst)", a, b,
                note="InFine uses the exact closed forms (2*Phi(-sqrt(x)), e^(-x/2)); QuantLib goes through the incomplete gamma "
                     "(series, accuracy ~1e-7). Checked: e^(-2.7055/2) = 0.2585283292834038 = InFine value to the last bit; "
                     "the difference comes from QuantLib.")
    gf = ql.GammaFunction()
    a, b = maxrel(inf["loggamma"], [gf.logValue(x) for x in inp["loggamma_points"]])
    rec.add("ln Gamma(x) (TimeSeries internal)", "x in {0.3,1,2.5,7,15.5,120} (worst)", a, b)

    # ---------------- Risk ----------------
    for key, lab in [("pnl1000", "P&L Student nu=4, n=1000"), ("pnl250", "P&L normal, n=250")]:
        pnl = np.array(inp[key])
        n = len(pnl)
        rs = ql.RiskStatistics()
        for x in pnl:
            rs.add(float(x))
        for ci, c in enumerate(inp["confidences"]):
            qvar, qes = rs.valueAtRisk(c), rs.expectedShortfall(c)
            ivar, ivarl, ies = inf[f"hvar_lower_{key}"][ci], inf[f"hvar_linear_{key}"][ci], inf[f"hes_{key}"][ci]
            losses = np.sort(-pnl)
            k_inf = int(np.where(losses == ivar)[0][0]) + 1
            k_ql = int(np.where(losses == qvar)[0][0]) + 1
            if abs(ivar - qvar) > 1e-9 * abs(qvar):
                note = (f"InFine = L_(ceil(n*alpha)) = L_({k_inf}) (lower quantile of the losses, tolerance 1e-12 on n*alpha); "
                        f"QuantLib = -percentile_P&L(1-alpha) = L_({k_ql}). Structural: the lower quantile of the P&L at 1-alpha "
                        f"is the UPPER quantile of the losses when n(1-alpha) is an integer (here {n * (1 - c)!r}). Both are "
                        "valid empirical quantiles.")
            else:
                note = f"Same order statistic L_({k_inf}). " + (
                    "Rounding coincidence: n(1-alpha) = " + repr(n * (1 - c)) + " is above the exact integer, QuantLib falls back "
                    "on L_(n*alpha); in exact arithmetic QuantLib would give L_(n*alpha+1) (cf. alpha=0.9)."
                    if abs(n * (1 - c) - round(n * (1 - c))) < 1e-6 else "n*alpha is not an integer: both definitions coincide.")
            rec.add("Historical VaR", f"{lab}, alpha={c}", ivar, qvar, note=note)
            # ES: QuantLib = mean of the P&L strictly below -VaR_QuantLib
            tailql = pnl[pnl < -qvar]
            es_ql_manual = -min(tailql.mean(), 0.0)
            rec.add("Historical expected shortfall", f"{lab}, alpha={c}", ies, qes,
                    note=f"InFine = Acerbi-Tasche tail mean (exact mass 1-alpha = {n * (1 - c):g} scenarios, fraction of the "
                         f"boundary scenario); QuantLib = mean of the P&L strictly below -VaR_QuantLib ({len(tailql)} scenarios), "
                         f"recomputed by hand {es_ql_manual:.6f}.")
            rec.add("Historical VaR, interpolated (type 7)", f"{lab}, alpha={c}", ivarl, float(np.quantile(-pnl, c)),
                    note="No QuantLib equivalent: reference numpy.quantile (linear, Hyndman-Fan 7).")
            m_, s_ = rs.mean(), rs.standardDeviation()
            perc = ql.InverseCumulativeNormal(m_, s_)(1 - c)
            gvar = -min(perc, 0.0)
            ges = -min(m_ - s_ * s_ * ql.NormalDistribution(m_, s_)(perc) / (1 - c), 0.0)
            rec.add("Gaussian VaR", f"{lab}, alpha={c}", inf[f"pvar_{key}"][ci], gvar,
                    note="QuantLib gaussianValueAtRisk formula (not exposed in Python) rebuilt with the QuantLib "
                         "InverseCumulativeNormal; sample mean / standard deviation (n-1).")
            rec.add("Gaussian ES", f"{lab}, alpha={c}", inf[f"pes_{key}"][ci], ges,
                    note="QuantLib gaussianExpectedShortfall formula rebuilt with QuantLib building blocks.")
    ss = ql.SequenceStatistics(4)
    for row in inp["returns"]:
        ss.add(row)
    C = ss.covariance()
    qC = np.array([[C[i][j] for j in range(4)] for i in range(4)])
    a, b = maxrel(inf["cov_sample"], qC)
    rec.add("Sample covariance (n-1)", "500 x 4 returns (worst element)", a, b)
