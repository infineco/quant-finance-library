using System;
using System.Collections.Generic;
using InFine.QuantFinance.Numerics;

namespace InFine.QuantFinance.Volatility
{
    /// <summary>
    /// Dupire local volatility tabulated on the steps of a simulation grid and on a uniform grid of <c>ln S</c>: the host
    /// side of <c>InFine.QuantFinance.Models.Concepts.LocalVolatilityGrid</c>, which a Monte Carlo diffusion reads on CPU
    /// or GPU. Built once per pricing by <see cref="Build(LocalVolatilitySurface, IReadOnlyList{double}, int, double, double)"/>.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><b>Rows.</b> Row <c>i</c> serves the step <c>[t_i, t_{i+1}]</c> of the pillar times and holds
    /// <c>sigma_loc(tau_i, S)</c> at <c>tau_i = t_i + f (t_{i+1} - t_i)</c>, with <c>f</c> the <c>stepFraction</c>
    /// (default <see cref="DefaultStepFraction"/> = 1/2, the midpoint). The diffusion applies one volatility to the whole
    /// step, so the time dependence enters as <c>sigma^2(tau) dt</c> in place of <c>int sigma^2 dt</c>: with <c>tau</c> at the
    /// midpoint that is the midpoint rule (error second order in <c>dt</c> per step), at the start of the step the
    /// left-rectangle rule (first order). The spatial dependence is frozen at the spot of the start of the step whatever
    /// <c>tau</c> is, which is the first-order weak error of the Euler scheme. The start of the step could not serve for the
    /// first row anyway: the surface has no local volatility at <c>t = 0</c> (<see cref="LocalVolatilitySurface"/> throws),
    /// and next to it the wings of a smile blow up as the expiry shrinks.</item>
    /// <item><b>Nodes.</b> The same <c>nodeCount</c> nodes, uniform in <c>ln S</c> on <c>[lnSMin, lnSMax]</c>, serve every
    /// row, so the kernel needs no per-row axis. The node value is the surface's floored local volatility at
    /// <c>k = ln S - ln F(tau_i)</c>, the same number as <see cref="LocalVolatilitySurface.LocalVolatility"/>; floors
    /// are counted in <see cref="FlaggedNodeCount"/>.</item>
    /// <item><b>Default range.</b> <see cref="Build(LocalVolatilitySurface, IReadOnlyList{double}, int, double, double)"/>
    /// takes the union over the rows (and the spot at time 0) of <c>ln F(tau_i) +/- z sqrt(w(tau_i, 0))</c>, with
    /// <c>w</c> the at-the-money total variance of the implied surface and <c>z</c> =
    /// <see cref="DefaultStandardDeviations"/> = 6 standard deviations: a path leaves it with probability of the order
    /// of 1e-9 per date under the at-the-money volatility, and outside the grid the volatility is the end value (flat).
    /// <see cref="DefaultNodeCount"/> = 1024 nodes then give a spacing of about 0.005 in <c>ln S</c> for a three-year
    /// surface with 40% at-the-money volatility. The linear interpolation error is at most <c>h^2 max|sigma''| / 8</c>.</item>
    /// <item><b>Accuracy of the simulation.</b> The Euler scheme with a frozen volatility has a first-order weak error, so
    /// the price bias is proportional to the step. For the SSVI surface of the tests (three years, 40% skew) on 216 steps
    /// graded from 1/192 year at the short end, the bias is up to 10 bp of implied volatility on a 2-standard-deviation
    /// short-dated put and below 5 bp elsewhere; halving the steps halves it, and the Richardson combination of two step
    /// sizes on the same Brownian path removes it (to under 1 bp in that test).</item>
    /// </list>
    /// </remarks>
    public sealed class LocalVolatilityTable
    {
        /// <summary>Default number of <c>ln S</c> nodes per row: 1024.</summary>
        public const int DefaultNodeCount = 1024;

        /// <summary>Default half-width of the <c>ln S</c> range, in at-the-money standard deviations: 6.</summary>
        public const double DefaultStandardDeviations = 6.0;

        /// <summary>Default position of the evaluation time inside a step: 0.5, the midpoint.</summary>
        public const double DefaultStepFraction = 0.5;

        readonly double[] _values;
        readonly double[] _times;
        readonly double _inverseStep;

        LocalVolatilityTable(double[] values, double[] times, int nodeCount, double lnSMin, double lnSMax, int flagged)
        {
            _values = values;
            _times = times;
            RowCount = times.Length;
            NodeCount = nodeCount;
            LnSMin = lnSMin;
            LnSMax = lnSMax;
            _inverseStep = (nodeCount - 1) / (lnSMax - lnSMin);
            FlaggedNodeCount = flagged;
        }

        /// <summary>Number of rows: the number of simulation steps.</summary>
        public int RowCount { get; }

        /// <summary>Number of <c>ln S</c> nodes per row.</summary>
        public int NodeCount { get; }

        /// <summary>Log-spot of the first node.</summary>
        public double LnSMin { get; }

        /// <summary>Log-spot of the last node.</summary>
        public double LnSMax { get; }

        /// <summary>Distance between two nodes in <c>ln S</c>.</summary>
        public double Step => 1.0 / _inverseStep;

        /// <summary>Number of nodes where the local variance was floored or clamped (see <see cref="LocalVarianceFlags"/>).</summary>
        public int FlaggedNodeCount { get; }

        /// <summary>
        /// Row-major volatilities, <c>Values[row * NodeCount + node]</c>, ready for the constructor of
        /// <c>LocalVolatilityGrid</c> (which copies them). The table owns the array: do not modify it.
        /// </summary>
        public double[] Values => _values;

        /// <summary>The time at which row <paramref name="row"/> was evaluated, inside its step.</summary>
        public double EvaluationTime(int row) => _times[row];

        /// <summary>Log-spot of node <paramref name="node"/>.</summary>
        public double LogSpot(int node) => LnSMin + node / _inverseStep;

        /// <summary>
        /// Volatility of row <paramref name="row"/> at log-spot <paramref name="lnS"/>: linear interpolation between the
        /// nodes, flat outside the range, by the same kernel as the simulation (<see cref="UniformGridKernels.LinearFlat"/>).
        /// </summary>
        public double Volatility(int row, double lnS)
        {
            if ((uint)row >= (uint)RowCount) throw new ArgumentOutOfRangeException(nameof(row));
            if (double.IsNaN(lnS)) throw new ArgumentOutOfRangeException(nameof(lnS), lnS, "The log-spot must not be NaN.");
            return UniformGridKernels.LinearFlat(_values, row * NodeCount, NodeCount, LnSMin, _inverseStep, lnS);
        }

        /// <summary>
        /// Tabulates the local volatility of <paramref name="surface"/> on the steps of <paramref name="pillarTimes"/>, over a
        /// <c>ln S</c> range derived from the surface (see the class remarks).
        /// </summary>
        /// <param name="surface">the local volatility.</param>
        /// <param name="pillarTimes">simulation pillar times in years: finite, strictly increasing, from <c>t_0 &gt;= 0</c>;
        /// <c>Count - 1</c> steps (what <c>SimulationGrid.ToTimesArray()</c> gives).</param>
        /// <param name="nodeCount">nodes per row, at least 2.</param>
        /// <param name="standardDeviations">half-width of the range in at-the-money standard deviations, positive.</param>
        /// <param name="stepFraction">position of the evaluation time in each step, in [0, 1]; 0 needs <c>t_0 &gt; 0</c>.</param>
        public static LocalVolatilityTable Build(LocalVolatilitySurface surface, IReadOnlyList<double> pillarTimes,
            int nodeCount = DefaultNodeCount, double standardDeviations = DefaultStandardDeviations, double stepFraction = DefaultStepFraction)
        {
            ArgumentNullException.ThrowIfNull(surface);
            if (!(standardDeviations > 0.0) || double.IsInfinity(standardDeviations))
                throw new ArgumentOutOfRangeException(nameof(standardDeviations), standardDeviations, "The range must be a finite positive number of standard deviations.");
            double[] taus = EvaluationTimes(pillarTimes, stepFraction);

            var forwards = surface.ImpliedSurface.Forwards;
            double lnMin = Math.Log(forwards.Forward(Math.Max(0.0, pillarTimes[0])));
            double lnMax = lnMin;
            foreach (double tau in taus)
            {
                double lnF = Math.Log(forwards.Forward(tau));
                double half = standardDeviations * Math.Sqrt(Math.Max(0.0, surface.ImpliedSurface.TotalVariance(tau, 0.0)));
                lnMin = Math.Min(lnMin, lnF - half);
                lnMax = Math.Max(lnMax, lnF + half);
            }
            if (!(lnMax > lnMin) || !double.IsFinite(lnMin) || !double.IsFinite(lnMax))
                throw new ArgumentException("The surface gives no usable log-spot range; pass lnSMin and lnSMax explicitly.", nameof(surface));
            return Fill(surface, taus, nodeCount, lnMin, lnMax);
        }

        /// <summary>Same as the default build, over an explicit log-spot range.</summary>
        /// <param name="surface">the local volatility.</param>
        /// <param name="pillarTimes">simulation pillar times, as above.</param>
        /// <param name="lnSMin">log-spot of the first node.</param>
        /// <param name="lnSMax">log-spot of the last node, above <paramref name="lnSMin"/>.</param>
        /// <param name="nodeCount">nodes per row, at least 2.</param>
        /// <param name="stepFraction">position of the evaluation time in each step, in [0, 1].</param>
        public static LocalVolatilityTable Build(LocalVolatilitySurface surface, IReadOnlyList<double> pillarTimes,
            double lnSMin, double lnSMax, int nodeCount = DefaultNodeCount, double stepFraction = DefaultStepFraction)
        {
            ArgumentNullException.ThrowIfNull(surface);
            if (!(double.IsFinite(lnSMin) && double.IsFinite(lnSMax) && lnSMax > lnSMin))
                throw new ArgumentException("The log-spot range must be finite and increasing.", nameof(lnSMax));
            return Fill(surface, EvaluationTimes(pillarTimes, stepFraction), nodeCount, lnSMin, lnSMax);
        }

        static double[] EvaluationTimes(IReadOnlyList<double> pillarTimes, double stepFraction)
        {
            ArgumentNullException.ThrowIfNull(pillarTimes);
            if (pillarTimes.Count < 2) throw new ArgumentException("At least two pillar times (one step) are required.", nameof(pillarTimes));
            if (!(stepFraction >= 0.0 && stepFraction <= 1.0))
                throw new ArgumentOutOfRangeException(nameof(stepFraction), stepFraction, "The step fraction must lie in [0, 1].");
            double previous = pillarTimes[0];
            if (!(previous >= 0.0) || double.IsInfinity(previous))
                throw new ArgumentException("Pillar times must be finite and non-negative.", nameof(pillarTimes));
            var taus = new double[pillarTimes.Count - 1];
            for (int i = 0; i < taus.Length; ++i)
            {
                double next = pillarTimes[i + 1];
                if (!(next > previous) || double.IsInfinity(next))
                    throw new ArgumentException("Pillar times must be finite and strictly increasing.", nameof(pillarTimes));
                taus[i] = previous + stepFraction * (next - previous);
                if (!(taus[i] > 0.0))
                    throw new ArgumentException("The local volatility is undefined at t = 0: use a step fraction above 0 or start after 0.", nameof(stepFraction));
                previous = next;
            }
            return taus;
        }

        static LocalVolatilityTable Fill(LocalVolatilitySurface surface, double[] taus, int nodeCount, double lnSMin, double lnSMax)
        {
            if (nodeCount < 2) throw new ArgumentOutOfRangeException(nameof(nodeCount), nodeCount, "At least two nodes per row are required.");
            double inverseStep = (nodeCount - 1) / (lnSMax - lnSMin);
            var values = new double[checked(taus.Length * nodeCount)];
            int flagged = 0;
            for (int row = 0; row < taus.Length; ++row)
            {
                double lnF = Math.Log(surface.ImpliedSurface.Forwards.Forward(taus[row]));
                for (int node = 0; node < nodeCount; ++node)
                {
                    double lnS = lnSMin + node / inverseStep;
                    var e = surface.Evaluate(taus[row], lnS - lnF);
                    if (!e.IsRegular) ++flagged;
                    values[row * nodeCount + node] = Math.Sqrt(e.LocalVariance);
                }
            }
            return new LocalVolatilityTable(values, taus, nodeCount, lnSMin, lnSMax, flagged);
        }
    }
}
