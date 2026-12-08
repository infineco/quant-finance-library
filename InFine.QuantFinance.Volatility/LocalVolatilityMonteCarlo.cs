using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Volatility
{
    /// <summary>
    /// Host-side Monte Carlo paths of the spot under a Dupire local volatility: the log-Euler scheme of
    /// <c>InFine.QuantFinance.Models.Diffusion.LocalVolatilityDiffusion</c> on the host, with no Hybridizer type, so it runs on
    /// any machine (Apple Silicon included). Use the kernel diffusion when the paths are needed on a GPU or in a vectorised
    /// payoff pipeline; use this class to price or test a product on the CPU from standard normal draws that you supply
    /// (pseudo-random or quasi-random with a Brownian bridge), or to check the kernel.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><b>Scheme.</b> Step <c>i</c> over <c>[t_i, t_{i+1}]</c> is
    /// <c>ln S_{i+1} = ln S_i + ln(F(t_{i+1}) / F(t_i)) - sigma^2 dt / 2 + sigma sqrt(dt) Z_i</c> with
    /// <c>sigma = table.Volatility(i, ln S_i)</c> (the volatility is frozen at the start of the step, row <c>i</c> of the
    /// <see cref="LocalVolatilityTable"/> holds <c>sigma_loc</c> at the middle of the step by default). The drift is the step
    /// forward of the surface's <see cref="VolatilitySurface.Forwards"/>, which is <c>(r - q) dt</c> for deterministic rates and
    /// dividends, so <c>S / F</c> is a martingale on the grid whatever the table: given <c>ln S_i</c> the step is exactly
    /// log-normal with unit mean growth. The first path value is the forward at the first pillar (the spot when it is 0).</item>
    /// <item><b>Same numbers as the kernel.</b> The table lookup is the kernel's (<c>UniformGridKernels.LinearFlat</c>), so on the
    /// same table and the same draws the log-spot differs from <c>LocalVolatilityDiffusion</c> only by the rounding of
    /// <c>exp</c>, <c>log</c> and <c>sqrt</c> (the coherence tests compare them: 1.6e-14 over 1009 paths of 72 steps).</item>
    /// <item><b>Accuracy.</b> The weak error of the scheme is first order in the step (frozen volatility), see
    /// <see cref="LocalVolatilityTable"/>. <see cref="CoarsenNormals"/> turns the draws of a grid into the draws of the same grid
    /// with every other pillar removed, driven by the same Brownian path, so that <c>2 P_fine - P_coarse</c> cancels the first-order term.</item>
    /// <item>Instances are immutable; <see cref="SimulatePath"/> does not allocate and is safe to call from several threads.</item>
    /// </list>
    /// </remarks>
    public sealed class LocalVolatilityMonteCarlo
    {
        readonly LocalVolatilityTable _table;
        readonly double[] _times;
        readonly double[] _drift;
        readonly double[] _sqrtStep;
        readonly double _logStart;

        /// <summary>Creates the simulator.</summary>
        /// <param name="surface">the local volatility; its implied surface's <see cref="VolatilitySurface.Forwards"/> gives the drift.</param>
        /// <param name="pillarTimes">simulation times in years: finite, strictly increasing, from <c>t_0 &gt;= 0</c>, at least two
        /// (one step); the paths hold the spot at each of them.</param>
        /// <param name="nodeCount">nodes of the table per step, see <see cref="LocalVolatilityTable.Build(LocalVolatilitySurface, IReadOnlyList{double}, int, double, double)"/>.</param>
        /// <param name="standardDeviations">half-width of the table's <c>ln S</c> range in at-the-money standard deviations.</param>
        /// <param name="stepFraction">position of the evaluation time inside each step.</param>
        public LocalVolatilityMonteCarlo(LocalVolatilitySurface surface, IReadOnlyList<double> pillarTimes,
            int nodeCount = LocalVolatilityTable.DefaultNodeCount,
            double standardDeviations = LocalVolatilityTable.DefaultStandardDeviations,
            double stepFraction = LocalVolatilityTable.DefaultStepFraction)
        {
            ArgumentNullException.ThrowIfNull(surface);
            _table = LocalVolatilityTable.Build(surface, pillarTimes, nodeCount, standardDeviations, stepFraction);
            _times = new double[pillarTimes.Count];
            for (int i = 0; i < _times.Length; ++i) _times[i] = pillarTimes[i];
            var forwards = surface.ImpliedSurface.Forwards;
            _drift = new double[_times.Length - 1];
            _sqrtStep = new double[_times.Length - 1];
            double lnPrevious = Math.Log(forwards.Forward(_times[0]));
            _logStart = lnPrevious;
            for (int i = 0; i < _drift.Length; ++i)
            {
                double lnNext = Math.Log(forwards.Forward(_times[i + 1]));
                _drift[i] = lnNext - lnPrevious;
                _sqrtStep[i] = Math.Sqrt(_times[i + 1] - _times[i]);
                lnPrevious = lnNext;
            }
        }

        /// <summary>The tabulated local volatility the paths read (flagged nodes, range and spacing are on it).</summary>
        public LocalVolatilityTable Table => _table;

        /// <summary>Number of steps: one less than the number of pillar times.</summary>
        public int Steps => _drift.Length;

        /// <summary>The pillar times (a copy).</summary>
        public double[] Times => (double[])_times.Clone();

        /// <summary>The level at the first pillar: the forward <c>F(t_0)</c>, the spot when <c>t_0 = 0</c>.</summary>
        public double Start => Math.Exp(_logStart);

        /// <summary>
        /// One path: <paramref name="spots"/>[0] is <see cref="Start"/> and <paramref name="spots"/>[i] the level at pillar
        /// <c>i</c>, from the standard normal draws <paramref name="normals"/>[0 .. Steps - 1].
        /// </summary>
        /// <param name="normals">at least <see cref="Steps"/> standard normal draws, one per step.</param>
        /// <param name="spots">at least <see cref="Steps"/> + 1 values, written.</param>
        /// <exception cref="ArgumentException">a span is too short.</exception>
        public void SimulatePath(ReadOnlySpan<double> normals, Span<double> spots)
        {
            int steps = _drift.Length;
            if (normals.Length < steps) throw new ArgumentException("One standard normal draw per step is required.", nameof(normals));
            if (spots.Length < steps + 1) throw new ArgumentException("Room for Steps + 1 levels is required.", nameof(spots));
            double lnS = _logStart;
            spots[0] = Math.Exp(lnS);
            for (int i = 0; i < steps; ++i)
            {
                double sigma = _table.Volatility(i, lnS);
                double sqrtDt = _sqrtStep[i];
                lnS += _drift[i] - 0.5 * sigma * sigma * sqrtDt * sqrtDt + sigma * sqrtDt * normals[i];
                spots[i + 1] = Math.Exp(lnS);
            }
        }

        /// <summary>
        /// The standard normal draws of the coarse grid that keeps every other pillar of <paramref name="fineTimes"/> (the first,
        /// the third, ...), driven by the same Brownian path as <paramref name="fineNormals"/>: the sum of two consecutive
        /// increments <c>sqrt(dt_a) Z_a + sqrt(dt_b) Z_b</c> divided by <c>sqrt(dt_a + dt_b)</c>. Used for the Richardson
        /// combination <c>2 P_fine - P_coarse</c>, which removes the first-order weak error of the scheme; the maturity of the
        /// option must be a pillar of the coarse grid.
        /// </summary>
        /// <param name="fineTimes">pillar times of the fine grid, an odd number (an even number of steps).</param>
        /// <param name="fineNormals">one draw per fine step.</param>
        /// <param name="coarseNormals">written, one draw per coarse step: <c>(fineTimes.Length - 1) / 2</c>.</param>
        /// <exception cref="ArgumentException">the grid has an odd number of steps or a span has the wrong length.</exception>
        public static void CoarsenNormals(ReadOnlySpan<double> fineTimes, ReadOnlySpan<double> fineNormals, Span<double> coarseNormals)
        {
            int steps = fineTimes.Length - 1;
            if (steps < 2 || (steps & 1) != 0) throw new ArgumentException("The fine grid needs an even number of steps, at least 2.", nameof(fineTimes));
            if (fineNormals.Length < steps) throw new ArgumentException("One draw per fine step is required.", nameof(fineNormals));
            if (coarseNormals.Length < steps / 2) throw new ArgumentException("Room for one draw per coarse step is required.", nameof(coarseNormals));
            for (int c = 0; c < steps / 2; ++c)
            {
                double dtA = fineTimes[2 * c + 1] - fineTimes[2 * c];
                double dtB = fineTimes[2 * c + 2] - fineTimes[2 * c + 1];
                coarseNormals[c] = (Math.Sqrt(dtA) * fineNormals[2 * c] + Math.Sqrt(dtB) * fineNormals[2 * c + 1]) / Math.Sqrt(dtA + dtB);
            }
        }

        /// <summary>The pillar times with every other one removed, starting with the first: the coarse grid of <see cref="CoarsenNormals"/>.</summary>
        /// <param name="fineTimes">an odd number of pillar times.</param>
        public static double[] CoarsenTimes(IReadOnlyList<double> fineTimes)
        {
            ArgumentNullException.ThrowIfNull(fineTimes);
            int steps = fineTimes.Count - 1;
            if (steps < 2 || (steps & 1) != 0) throw new ArgumentException("The fine grid needs an even number of steps, at least 2.", nameof(fineTimes));
            var coarse = new double[steps / 2 + 1];
            for (int i = 0; i < coarse.Length; ++i) coarse[i] = fineTimes[2 * i];
            return coarse;
        }
    }
}
