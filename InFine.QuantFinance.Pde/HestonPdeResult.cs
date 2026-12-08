using System;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// The outcome of a Heston finite-difference pricing: the value and sensitivities at the initial spot and variance, and the
    /// whole solution at valuation time on the grid. Immutable.
    /// <para>
    /// Values are read from the tensor cubic through the 4 x 4 nodes around the point, in <c>ln S</c> and in <c>v</c>
    /// (<see cref="FdmKernels.InterpolateCubic"/> twice). <see cref="Delta"/> = <c>V_x / S</c> and <see cref="Gamma"/> =
    /// <c>(V_xx - V_x) / S^2</c> with <c>x = ln S</c>, as in <see cref="PdeResult"/>.
    /// </para>
    /// </summary>
    public sealed class HestonPdeResult
    {
        private readonly PdeGrid _spotGrid;
        private readonly PdeGrid _varianceGrid;
        private readonly double[] _values;

        internal HestonPdeResult(PdeGrid spotGrid, PdeGrid varianceGrid, double[] values, double spot, double variance)
        {
            _spotGrid = spotGrid;
            _varianceGrid = varianceGrid;
            _values = values;
            Spot = spot;
            Variance = variance;
            Evaluate(spot, variance, out var price, out var delta, out var gamma, out var dv);
            Price = price;
            Delta = delta;
            Gamma = gamma;
            VarianceSensitivity = dv;
        }

        /// <summary>The initial spot.</summary>
        public double Spot { get; }

        /// <summary>The initial variance <c>v0</c>.</summary>
        public double Variance { get; }

        /// <summary>The value at <c>(Spot, Variance)</c>.</summary>
        public double Price { get; }

        /// <summary><c>dV/dS</c> at <c>(Spot, Variance)</c>.</summary>
        public double Delta { get; }

        /// <summary><c>d2V/dS2</c> at <c>(Spot, Variance)</c>.</summary>
        public double Gamma { get; }

        /// <summary><c>dV/dv0</c>, the sensitivity to the initial variance.</summary>
        public double VarianceSensitivity { get; }

        /// <summary>
        /// <c>dV/d sqrt(v0)</c> = <c>2 sqrt(v0) dV/dv0</c>: the sensitivity to the initial volatility, the Heston vega of a trader
        /// who bumps the instantaneous volatility with the other parameters fixed.
        /// </summary>
        public double Vega => 2.0 * Math.Sqrt(Variance) * VarianceSensitivity;

        /// <summary>Node locations in spot, <c>exp</c> of the log-spot grid.</summary>
        public ReadOnlySpan<double> Spots => _spotGrid.Spots;

        /// <summary>Node locations in variance, from 0 to the upper bound of the grid.</summary>
        public ReadOnlySpan<double> Variances => _varianceGrid.LogSpots;

        /// <summary>The solution at valuation time: node <c>(i, j)</c> (spot <c>i</c>, variance <c>j</c>) is at <c>j * Spots.Length + i</c>.</summary>
        public ReadOnlySpan<double> Values => _values;

        /// <summary>The solution at another point of the grid, by the tensor cubic used for the price.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The point is outside the grid.</exception>
        public double ValueAt(double spot, double variance)
        {
            Evaluate(spot, variance, out var value, out _, out _, out _);
            return value;
        }

        private void Evaluate(double spot, double variance, out double value, out double delta, out double gamma, out double dv)
        {
            var nx = _spotGrid.Size;
            var nv = _varianceGrid.Size;
            if (!(spot >= _spotGrid.S[0]) || !(spot <= _spotGrid.S[nx - 1]))
                throw new ArgumentOutOfRangeException(nameof(spot), spot, "The spot is outside the grid.");
            if (!(variance >= _varianceGrid.X[0]) || !(variance <= _varianceGrid.X[nv - 1]))
                throw new ArgumentOutOfRangeException(nameof(variance), variance, "The variance is outside the grid.");

            // the stencil of FdmKernels.InterpolateCubic for the variance axis
            var lo = 0;
            var hi = nv - 1;
            while (hi - lo > 1)
            {
                var mid = (lo + hi) >> 1;
                if (_varianceGrid.X[mid] <= variance) lo = mid;
                else hi = mid;
            }
            var start = Math.Max(0, Math.Min(lo - 1, nv - 4));

            var xq = Math.Log(spot);
            var line = new double[nx];
            var vs = new double[4];
            var u = new double[4];
            var ux = new double[4];
            var uxx = new double[4];
            for (var m = 0; m < 4; m++)
            {
                var j = start + m;
                Array.Copy(_values, j * nx, line, 0, nx);
                FdmKernels.InterpolateCubic(_spotGrid.X, line, nx, xq, out u[m], out ux[m], out uxx[m]);
                vs[m] = _varianceGrid.X[j];
            }
            FdmKernels.InterpolateCubic(vs, u, 4, variance, out value, out dv, out _);
            FdmKernels.InterpolateCubic(vs, ux, 4, variance, out var slope, out _, out _);
            FdmKernels.InterpolateCubic(vs, uxx, 4, variance, out var curvature, out _, out _);
            delta = slope / spot;
            gamma = (curvature - slope) / (spot * spot);
        }
    }
}
