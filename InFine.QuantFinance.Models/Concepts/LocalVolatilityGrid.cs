using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.Numerics;
using System;

namespace InFine.QuantFinance.Models.Concepts
{
    /// <summary>
    /// Local volatility <c>sigma(t_i, ln S)</c> tabulated on the simulation steps and on a uniform grid of <c>ln S</c>, read
    /// by <see cref="Diffusion.EquityDiffusion{Volatility, Rate, LogSpot, Brownian, Schedule}"/> in place of a constant
    /// volatility: a Dupire local-volatility model on CPU, AVX and GPU, with no change to the diffusion kernel.
    /// <para>
    /// Row <c>i</c> is the volatility applied on the step <c>[t_i, t_{i+1}]</c>: <c>EquityDiffusion</c> reads
    /// <c>volatility[lnS, simId, i]</c> at the log-spot of the start of the step. The volatility of the step is the
    /// local volatility at the time and the nodes chosen when the table is built (see
    /// <c>InFine.QuantFinance.Volatility.LocalVolatilityTable</c>, which fills it from a <c>LocalVolatilitySurface</c>);
    /// the grid itself only stores and interpolates numbers.
    /// </para>
    /// <para>
    /// The indexer interpolates linearly in <c>ln S</c> inside the row and is flat outside the grid (the end value):
    /// <see cref="UniformGridKernels.LinearFlat"/>. It allocates nothing, throws nothing and has no data dependent
    /// loop; a time index outside <c>[0, RowCount - 1]</c> is clamped to the nearest row, so it never reads outside the
    /// table. The log-spot must be finite. The simulation index is ignored (the volatility is deterministic).
    /// </para>
    /// </summary>
    public class LocalVolatilityGrid : IVolatility
    {
        int _rowCount;
        int _nodeCount;
        double _lnSMin;
        double _inverseStep;
        double[] _values;

        /// <summary>Copies the table.</summary>
        /// <param name="values">row-major volatilities, <c>values[row * nodeCount + node]</c>: row <c>i</c> is the step
        /// <c>[t_i, t_{i+1}]</c>, node <c>j</c> the log-spot <c>lnSMin + j (lnSMax - lnSMin) / (nodeCount - 1)</c>.</param>
        /// <param name="rowCount">number of simulation steps (the schedule's <c>PilarCount</c>), at least 1.</param>
        /// <param name="nodeCount">number of log-spot nodes per row, at least 2.</param>
        /// <param name="lnSMin">log-spot of the first node.</param>
        /// <param name="lnSMax">log-spot of the last node, above <paramref name="lnSMin"/>.</param>
        public LocalVolatilityGrid(double[] values, int rowCount, int nodeCount, double lnSMin, double lnSMax)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            if (rowCount < 1) throw new ArgumentOutOfRangeException(nameof(rowCount), rowCount, "At least one row is required.");
            if (nodeCount < 2) throw new ArgumentOutOfRangeException(nameof(nodeCount), nodeCount, "At least two nodes per row are required.");
            if (values.Length != (long)rowCount * nodeCount)
                throw new ArgumentException($"Expected {(long)rowCount * nodeCount} values (rowCount x nodeCount), got {values.Length}.", nameof(values));
            if (!(double.IsFinite(lnSMin) && double.IsFinite(lnSMax) && lnSMax > lnSMin))
                throw new ArgumentException("The log-spot range must be finite and increasing.", nameof(lnSMax));
            for (int k = 0; k < values.Length; ++k)
                if (!(values[k] >= 0.0) || double.IsInfinity(values[k]))
                    throw new ArgumentException($"Volatility {k} is {values[k]}: volatilities must be finite and non-negative.", nameof(values));
            _rowCount = rowCount;
            _nodeCount = nodeCount;
            _lnSMin = lnSMin;
            _inverseStep = (nodeCount - 1) / (lnSMax - lnSMin);
            _values = (double[])values.Clone();
        }

        /// <summary>Number of simulation steps (rows).</summary>
        public int RowCount { get { return _rowCount; } }

        /// <summary>Number of log-spot nodes per row.</summary>
        public int NodeCount { get { return _nodeCount; } }

        /// <summary>Log-spot of the first node.</summary>
        public double LnSMin { get { return _lnSMin; } }

        /// <summary>Log-spot of the last node.</summary>
        public double LnSMax { get { return _lnSMin + (_nodeCount - 1) / _inverseStep; } }

        /// <summary>Distance between two log-spot nodes.</summary>
        public double Step { get { return 1.0 / _inverseStep; } }

        /// <summary>The volatility stored at (<paramref name="timeIndex"/>, <paramref name="node"/>); host-side, for tests and diagnostics.</summary>
        public double NodeValue(int timeIndex, int node)
        {
            if ((uint)timeIndex >= (uint)_rowCount) throw new ArgumentOutOfRangeException(nameof(timeIndex));
            if ((uint)node >= (uint)_nodeCount) throw new ArgumentOutOfRangeException(nameof(node));
            return _values[timeIndex * _nodeCount + node];
        }

        [Kernel]
        private double Evaluate(double lnS, int timeIndex)
        {
            int row = Math.Max(0, Math.Min(timeIndex, _rowCount - 1));
            return UniformGridKernels.LinearFlat(_values, row * _nodeCount, _nodeCount, _lnSMin, _inverseStep, lnS);
        }

        /// <summary>The local volatility on the step starting at pillar <paramref name="timeIndex"/>, at log-spot <paramref name="lnS"/>.</summary>
        [Kernel] public double this[double lnS, int simId, int timeIndex] { get { return Evaluate(lnS, timeIndex); } }

        /// <summary>The local volatility on the step starting at pillar <paramref name="timeIndex"/>, at log-spot <paramref name="lnS"/>.</summary>
        [Kernel] public double this[double lnS, alignedindex simId, int timeIndex] { get { return Evaluate(lnS, timeIndex); } }
    }
}
