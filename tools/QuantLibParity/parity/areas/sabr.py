"""Fixed-beta SABR against QuantLib and an arithmetic normal integral."""
import mpmath as mp
import QuantLib as ql

NAME = "sabr"


def reference(c, k):
    f, t, a, b, r, n, shift = (c[key] for key in ("f", "t", "a", "b", "r", "n", "shift"))
    if c["kind"] == "normal":
        # Arithmetic beta zero has no log(F/K). Integrate x(z)/z instead of evaluating a log ratio.
        with mp.workdps(50):
            z = mp.mpf(n) * (f - k) / a
            integral = mp.quad(lambda u: 1 / mp.sqrt(1 - 2*r*z*u + (z*u)**2), [0, 1])
            return float(a * (1 + (2 - 3*r*r)*n*n*t/24) / integral)
    if shift:
        return ql.shiftedSabrVolatility(k, f, t, a, b, n, r, shift)
    return ql.sabrVolatility(k, f, t, a, b, n, r)


def run(h, rec):
    cases = []
    for kind, f, a, b, r, n, shift in (
        ("normal", -.005, .009, 0, -.35, .55, 0),
        ("black", .03, .04, .5, .25, .6, 0),
        ("shifted", -.005, .09, .75, -.4, .4, .035),
        ("black", .03, .22, 1, .2, 0, 0),
        ("shifted", -.005, .006, 0, .3, .45, .035),
    ):
        c = dict(kind=kind, f=f, t=2, a=a, b=b, r=r, n=n, shift=shift)
        c["strikes"] = [f + d for d in (-.015, -.01, -.005, 0, .005, .01, .015)]
        c["vols"] = [reference(c, k) for k in c["strikes"]]
        cases.append(c)

    for c, result in zip(cases, h.run(NAME, cases)):
        note = "50-digit mpmath quadrature" if c["kind"] == "normal" else "QuantLib Hagan Black volatility"
        for j, k in enumerate(c["strikes"]):
            case = f"{c['kind']} beta={c['b']} K={k}"
            rec.add("SABR volatility", case, result["model"][j], c["vols"][j], note)
            if c["n"] > 0:
                rec.add("SABR fitted volatility", case, result["fit"][j], c["vols"][j],
                        note + ", perturbed initial parameters, 1e-12 absolute RMS target")
