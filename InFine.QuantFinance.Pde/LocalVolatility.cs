using System;
using InFine.QuantFinance.Volatility;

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
        /// <summary>Default <c>minimumTime</c> of <see cref="FromSurface"/>: <c>1e-3</c> year, about a third of a day.</summary>
        public const double DefaultMinimumTime = 1e-3;

        /// <summary>
        /// The Dupire local volatility of an implied-volatility surface as a <see cref="LocalVolatility"/>:
        /// <c>(t, S) =&gt; surface.LocalVolatility(max(t, minimumTime), S)</c>.
        /// <para>
        /// <b>Why a floor on the time.</b> <see cref="LocalVolatilitySurface"/> needs <c>t &gt; 0</c> (the total variance
        /// vanishes at 0 and the formula is 0/0), but the engines evaluate the volatility on the time levels of every step,
        /// the first of which is <c>t = 0</c> (and read it there for the theta). Below <paramref name="minimumTime"/> the
        /// delegate returns the value at <paramref name="minimumTime"/>: a constant extension of the surface in time. The
        /// effect on a price is that of changing the volatility over <c>[0, minimumTime]</c> only, i.e. on a fraction
        /// <c>minimumTime / T</c> of the life of the option, and it is small where the local volatility at the very short end
        /// is close to that at <paramref name="minimumTime"/> (at the money and for moderate moneyness); in the wings of an SSVI
        /// surface the local volatility grows without bound as <c>t -&gt; 0</c> (<c>theta^(-gamma)</c> in <c>phi</c>), so a smaller
        /// floor does not make the prices more accurate there, it only exposes the clamps of the surface (<see
        /// cref="LocalVolatilitySurface.MaximumLocalVariance"/>).
        /// </para>
        /// <para>
        /// The surface evaluates its clamps and floors silently (see <see cref="LocalVolatilitySurface"/> and its flags): a
        /// surface with static arbitrage gives a floored local volatility, not an exception, and so a price. The returned
        /// delegate is cheap and allocation-free for an SSVI surface, and thread-safe if the surface is.
        /// </para>
        /// <para>
        /// Dependency: this is the only place where <c>Pde</c> sees <c>Volatility</c>; the surface library does not reference the
        /// finite-difference engines, and the engines read the surface only through this delegate.
        /// </para>
        /// </summary>
        /// <param name="surface">The local volatility of an implied surface.</param>
        /// <param name="minimumTime">Smallest time passed to the surface, positive and finite, in years.</param>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumTime"/> is not positive and finite.</exception>
        public static LocalVolatility FromSurface(LocalVolatilitySurface surface, double minimumTime = DefaultMinimumTime)
        {
            if (surface == null) throw new ArgumentNullException(nameof(surface));
            if (!(minimumTime > 0.0) || !double.IsFinite(minimumTime))
                throw new ArgumentOutOfRangeException(nameof(minimumTime), minimumTime, "The minimum time must be positive and finite.");
            return (t, s) => surface.LocalVolatility(t < minimumTime ? minimumTime : t, s);
        }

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
