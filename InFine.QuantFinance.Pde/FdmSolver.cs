using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Pde
{
    /// <summary>A Dirichlet end of the grid: the value imposed at each time level.</summary>
    internal sealed class DirichletBoundary
    {
        /// <summary>Value imposed by the step that lands on each level (the function just after the event of that level).</summary>
        public double[] AfterStep = Array.Empty<double>();

        /// <summary>Value of the function on the level after its events and exercise (just before them in calendar time).</summary>
        public double[] AfterConditions = Array.Empty<double>();

        public static DirichletBoundary Constant(int levels, double value)
        {
            var values = new double[levels];
            for (var i = 0; i < levels; i++) values[i] = value;
            return new DirichletBoundary { AfterStep = values, AfterConditions = values };
        }
    }

    /// <summary>
    /// What happens on the time levels besides the step, in the order of the backward roll: discrete knock-out
    /// monitoring, dividend jumps, early-exercise projection. Built by the engines.
    /// </summary>
    internal sealed class LevelConditions
    {
        public List<Dividend> Dividends = new List<Dividend>();
        public List<int> DividendLevels = new List<int>();

        /// <summary>Levels (by index) at which a discrete barrier is monitored; null for none.</summary>
        public bool[]? MonitorAt;
        public int BarrierIndex = -1;
        public bool BarrierIsUp;
        public double KnockOutRebate;

        /// <summary>Exercise value at the nodes; null for a European claim.</summary>
        public double[]? Exercise;

        /// <summary>Levels at which the exercise projection applies; null with <see cref="Exercise"/> set means every level.</summary>
        public bool[]? ExerciseAt;

        public bool DirichletLower;
        public bool DirichletUpper;

        /// <summary>
        /// Value of the claim at a stock level that dividend number <c>d</c> carries beyond a Dirichlet end of the grid,
        /// as a function of (dividend index, stock after the dividend). Null keeps the boundary value, which is right
        /// for a knock-out (a stock carried through the barrier is knocked out); a knock-in needs the vanilla value there.
        /// </summary>
        public Func<int, double, double>? BeyondBoundary;

        public void Apply(PdeGrid grid, int level, double[] values, double[] work)
        {
            var n = grid.Size;
            if (MonitorAt != null && MonitorAt[level] && BarrierIndex >= 0)
                FdmKernels.ApplyKnockOut(values, n, BarrierIndex, BarrierIsUp, KnockOutRebate);
            for (var d = 0; d < Dividends.Count; d++)
            {
                if (DividendLevels[d] != level) continue;
                FdmKernels.ApplyDividend(grid.S, grid.X, n, values, work, Dividends[d].Cash, Dividends[d].Proportion,
                    DirichletLower, DirichletUpper);
                if (BeyondBoundary == null) continue;
                for (var i = 0; i < n; i++)
                {
                    var after = Math.Max(grid.S[i] * (1.0 - Dividends[d].Proportion) - Dividends[d].Cash, 0.0);
                    if ((DirichletLower && after <= grid.S[0]) || (DirichletUpper && after >= grid.S[n - 1]))
                        values[i] = BeyondBoundary(d, after);
                }
            }
            if (Exercise != null && (ExerciseAt == null || ExerciseAt[level]))
                FdmKernels.ProjectExercise(values, Exercise, n);
        }
    }

    /// <summary>The backward roll of the theta scheme over a <see cref="TimeGrid"/>, host side around <see cref="FdmKernels"/>.</summary>
    internal static class FdmSolver
    {
        /// <summary>
        /// Rolls <paramref name="terminal"/> (the claim at maturity, events at maturity included) back to time 0 and returns the
        /// values there. On each level below the top: one step, <paramref name="afterStep"/>, the conditions, the Dirichlet
        /// values re-imposed, <paramref name="afterConditions"/>. The two callbacks (and for the top level too, with the terminal
        /// values) let an engine record the solution on a node.
        /// </summary>
        public static double[] Roll(PdeMarket market, PdeGrid grid, TimeGrid times, double[] terminal,
            DirichletBoundary? lower, DirichletBoundary? upper, LevelConditions? conditions,
            Action<int, double[]>? afterStep = null, Action<int, double[]>? afterConditions = null)
        {
            var n = grid.Size;
            var top = times.Top;
            var values = (double[])terminal.Clone();
            var sigma = new double[n];
            var lowerI = new double[n];
            var diagI = new double[n];
            var upperI = new double[n];
            var lowerE = new double[n];
            var diagE = new double[n];
            var upperE = new double[n];
            var rhs = new double[n];
            var scratch = new double[n];
            var work = new double[n];
            var dirichletLower = lower != null;
            var dirichletUpper = upper != null;

            afterStep?.Invoke(top, values);
            afterConditions?.Invoke(top, values);

            for (var j = top - 1; j >= 0; j--)
            {
                var tHi = times.Levels[j + 1];
                var tLo = times.Levels[j];
                var dt = tHi - tLo;
                var theta = times.Theta[j];
                var rate = market.Rate.Integral(tLo, tHi) / dt;
                var yield = market.DividendYield.Integral(tLo, tHi) / dt;

                FillSigma(market.Volatility, tLo, grid.S, sigma, n);
                FdmKernels.AssembleOperator(grid.S, grid.Dp, grid.Dm, sigma, rate, yield, n, dirichletLower, dirichletUpper,
                    lowerI, diagI, upperI);
                if (theta < 1.0)
                {
                    FillSigma(market.Volatility, tHi, grid.S, sigma, n);
                    FdmKernels.AssembleOperator(grid.S, grid.Dp, grid.Dm, sigma, rate, yield, n, dirichletLower, dirichletUpper,
                        lowerE, diagE, upperE);
                }

                var status = FdmKernels.ThetaStep(dt, theta, lowerE, diagE, upperE, lowerI, diagI, upperI, values, rhs, scratch, n,
                    dirichletLower, dirichletLower ? lower!.AfterStep[j] : 0.0,
                    dirichletUpper, dirichletUpper ? upper!.AfterStep[j] : 0.0);
                if (status != 0)
                    throw new InvalidOperationException($"The finite-difference system is singular at time {tLo} (row {status - 1}); check the volatility function and the grid.");

                afterStep?.Invoke(j, values);
                conditions?.Apply(grid, j, values, work);
                if (dirichletLower) values[0] = lower!.AfterConditions[j];
                if (dirichletUpper) values[n - 1] = upper!.AfterConditions[j];
                afterConditions?.Invoke(j, values);
            }
            return values;
        }

        private static void FillSigma(LocalVolatility volatility, double time, double[] spots, double[] sigma, int n)
        {
            for (var i = 0; i < n; i++)
            {
                var value = volatility(time, spots[i]);
                if (!(value >= 0.0) || double.IsInfinity(value))
                    throw new InvalidOperationException($"The volatility function returned {value} at time {time}, spot {spots[i]}; it must be finite and non-negative over the whole grid.");
                sigma[i] = value;
            }
        }
    }
}
