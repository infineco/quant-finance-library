using System;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// The volatility of the spot as a function of calendar time and level, <c>sigma(t, S)</c>: the diffusion coefficient
    /// of <c>dS = (r - q) S dt + sigma(t, S) S dW</c>. This is the single volatility abstraction of the finite-difference
    /// engines: a constant, a term structure (<see cref="LocalVolatilities.TimeDependent"/>) and a local-volatility surface
    /// (Dupire) are all this delegate, so a surface built elsewhere plugs in as <c>(t, s) =&gt; surface.LocalVolatility(t, s)</c>.
    /// <para>
    /// Contract for implementers: <c>t</c> is the time from valuation in years, in <c>[0, T]</c>, on the same clock as the
    /// rates and the event times; <c>spot</c> is the level of S, positive, inside the grid (the engines call it at every
    /// node of the grid, which spans roughly five standard deviations around the forward unless the options say otherwise,
    /// so a surface must be defined, finite and non-negative over that range; clamp or extrapolate flat outside the
    /// calibrated region). The value is the instantaneous (local) volatility, not an implied one. The delegate is called
    /// from one thread, about <c>SpaceNodes</c> times per time level, and should not allocate.
    /// </para>
    /// </summary>
    /// <param name="time">Time from valuation, years.</param>
    /// <param name="spot">Level of the underlying.</param>
    /// <returns>The local volatility, finite and non-negative.</returns>
    public delegate double LocalVolatility(double time, double spot);

    /// <summary>Factories for the common <see cref="LocalVolatility"/> functions.</summary>
    public static class LocalVolatilities
    {
        /// <summary>A constant volatility (Black-Scholes).</summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="volatility"/> is negative or not finite.</exception>
        public static LocalVolatility Constant(double volatility)
        {
            if (!(volatility >= 0.0) || !double.IsFinite(volatility))
                throw new ArgumentOutOfRangeException(nameof(volatility), volatility, "The volatility must be finite and non-negative.");
            return (t, s) => volatility;
        }

        /// <summary>
        /// A volatility that depends on time only, piecewise linear between the given points and flat outside them.
        /// With the engines' second-order scheme the price converges to Black-Scholes with the root-mean-square volatility
        /// <c>sqrt(integral of sigma^2 dt / T)</c> (a kink in <c>sigma(t)</c> costs some accuracy: put one in a time step
        /// boundary by choosing the steps, or accept the first-order error of the kink).
        /// </summary>
        /// <param name="times">Strictly increasing times, at least one.</param>
        /// <param name="volatilities">Volatility at each time, finite and non-negative.</param>
        /// <exception cref="ArgumentException">The arrays are empty, of different lengths or not valid.</exception>
        public static LocalVolatility TimeDependent(double[] times, double[] volatilities)
        {
            if (times == null) throw new ArgumentNullException(nameof(times));
            if (volatilities == null) throw new ArgumentNullException(nameof(volatilities));
            if (times.Length == 0 || times.Length != volatilities.Length)
                throw new ArgumentException("Times and volatilities must be non-empty and of the same length.");
            var t = (double[])times.Clone();
            var v = (double[])volatilities.Clone();
            for (var i = 0; i < t.Length; i++)
            {
                if (!double.IsFinite(t[i]) || (i > 0 && !(t[i] > t[i - 1])))
                    throw new ArgumentException("Times must be finite and strictly increasing.", nameof(times));
                if (!(v[i] >= 0.0) || !double.IsFinite(v[i]))
                    throw new ArgumentException("Volatilities must be finite and non-negative.", nameof(volatilities));
            }
            return (time, s) =>
            {
                if (time <= t[0]) return v[0];
                var last = t.Length - 1;
                if (time >= t[last]) return v[last];
                var lo = 0;
                var hi = last;
                while (hi - lo > 1)
                {
                    var mid = (lo + hi) >> 1;
                    if (t[mid] <= time) lo = mid;
                    else hi = mid;
                }
                var w = (time - t[lo]) / (t[hi] - t[lo]);
                return v[lo] + w * (v[hi] - v[lo]);
            };
        }
    }
}
