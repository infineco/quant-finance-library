using System;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// The outcome of a finite-difference pricing: the value and Greeks at the spot, and the whole solution at valuation time
    /// on the grid. Immutable.
    /// <para>
    /// The value and the derivatives at the spot are read from the local cubic through the four nodes around
    /// <c>ln S0</c> (<see cref="FdmKernels.InterpolateCubic"/>): <c>V</c> to <c>O(h^4)</c>, with <c>V_x</c> and <c>V_xx</c> the
    /// slope and curvature of the cubic in <c>x = ln S</c>, <see cref="Delta"/> = <c>V_x / S</c> and
    /// <see cref="Gamma"/> = <c>(V_xx - V_x) / S^2</c>. <see cref="Theta"/> is not a finite difference in time: it is
    /// <c>dV/dt</c> from the equation itself at <c>t = 0</c>, <c>-(a S^2 Gamma + (r - q) S Delta - r V)</c> with
    /// <c>a = sigma(0, S0)^2 / 2</c> and <c>r</c>, <c>q</c> the rates at time 0, which has the accuracy of
    /// <see cref="Gamma"/> (second order) where a one-step difference would be first order; it is 0 for an early-exercise
    /// option at a spot where it is worth its exercise value (there <c>V</c> does not depend on time).
    /// </para>
    /// </summary>
    public sealed class PdeResult
    {
        private readonly PdeGrid? _grid;
        private readonly double[] _values;

        internal PdeResult(PdeGrid? grid, double[] values, double spot, double price, double delta, double gamma, double theta)
        {
            _grid = grid;
            _values = values;
            Spot = spot;
            Price = price;
            Delta = delta;
            Gamma = gamma;
            Theta = theta;
        }

        /// <summary>The spot the result was computed for.</summary>
        public double Spot { get; }

        /// <summary>The value at the spot.</summary>
        public double Price { get; }

        /// <summary><c>dV/dS</c> at the spot.</summary>
        public double Delta { get; }

        /// <summary><c>d2V/dS2</c> at the spot.</summary>
        public double Gamma { get; }

        /// <summary><c>dV/dt</c> per year (negative for a long option losing time value), same convention as <c>OptionGreeks.Theta</c> in ClosedForm.</summary>
        public double Theta { get; }

        /// <summary>The grid the solution lives on, or null for a result that needed no grid (a knocked-out barrier option).</summary>
        public PdeGrid? Grid => _grid;

        /// <summary>The spot at each node of the grid; a single entry (the spot) when there is no grid.</summary>
        public ReadOnlySpan<double> Spots => _grid != null ? _grid.Spots : new[] { Spot };

        /// <summary>The solution at valuation time at each node of <see cref="Spots"/>.</summary>
        public ReadOnlySpan<double> Values => _values;

        /// <summary>
        /// The solution at valuation time at another spot, by the cubic interpolation in <c>ln S</c> used for the price.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="spot"/> is outside the grid.</exception>
        public double ValueAt(double spot)
        {
            Evaluate(spot, out var value, out _, out _);
            return value;
        }

        /// <summary>The value, delta and gamma at <paramref name="spot"/> (conventions of the class remarks).</summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="spot"/> is outside the grid.</exception>
        public void Evaluate(double spot, out double value, out double delta, out double gamma)
        {
            if (_grid == null)
            {
                value = _values[0];
                delta = 0.0;
                gamma = 0.0;
                return;
            }
            if (!(spot >= _grid.S[0]) || !(spot <= _grid.S[_grid.Size - 1]))
                throw new ArgumentOutOfRangeException(nameof(spot), spot, "The spot is outside the grid.");
            Read(_grid, _values, spot, out value, out delta, out gamma);
        }

        internal static void Read(PdeGrid grid, double[] values, double spot, out double value, out double delta, out double gamma)
        {
            FdmKernels.InterpolateCubic(grid.X, values, grid.Size, Math.Log(spot), out value, out var slope, out var curvature);
            delta = slope / spot;
            gamma = (curvature - slope) / (spot * spot);
        }

        /// <summary>A result whose value is a constant and whose sensitivities are zero.</summary>
        internal static PdeResult Constant(double spot, double value) =>
            new PdeResult(null, new[] { value }, spot, value, 0.0, 0.0, 0.0);

        /// <summary>Reads the price, delta, gamma and the equation theta at the spot from the solution at time 0.</summary>
        /// <param name="grid">The grid.</param>
        /// <param name="values">The solution at time 0 on the grid.</param>
        /// <param name="market">The market (spot, volatility and rates at time 0).</param>
        /// <param name="exerciseValue">Intrinsic value at the spot if the claim can be exercised at time 0, else NaN.</param>
        internal static PdeResult FromSolution(PdeGrid grid, double[] values, PdeMarket market, double exerciseValue)
        {
            var spot = market.Spot;
            Read(grid, values, spot, out var price, out var delta, out var gamma);
            var sigma = market.Volatility(0.0, spot);
            var rate = market.Rate.Rate(0.0);
            var yield = market.DividendYield.Rate(0.0);
            var theta = -(0.5 * sigma * sigma * spot * spot * gamma + (rate - yield) * spot * delta - rate * price);
            if (!double.IsNaN(exerciseValue) && price <= exerciseValue + 1e-9 * Math.Max(1.0, Math.Abs(exerciseValue)))
                theta = 0.0;
            return new PdeResult(grid, (double[])values.Clone(), spot, price, delta, gamma, theta);
        }
    }
}
