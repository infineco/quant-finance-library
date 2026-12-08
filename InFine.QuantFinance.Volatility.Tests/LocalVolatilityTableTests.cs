using System;
using Xunit;
using static InFine.QuantFinance.Volatility.Tests.TestHelpers;

namespace InFine.QuantFinance.Volatility.Tests
{
    /// <summary>
    /// The local-volatility table a Monte Carlo diffusion reads: node values against the surface, interpolation error
    /// against its textbook bound, flat extrapolation, the default range and the validation of the inputs.
    /// </summary>
    public class LocalVolatilityTableTests
    {
        const double Spot = 100.0, Rate = 0.03, Dividend = 0.015;

        // Same arbitrage-free surface as LocalVolatilityTests (eta (1 + |rho|) = 1.26 <= 2, gamma in (0, 1/2], increasing thetas).
        static readonly SsviParameters Parameters = new SsviParameters(-0.4, 0.9, 0.4);
        static readonly double[] Pillars = { 182.0 / 365, 1.0, 2.0, 3.0 };
        static readonly double[] Thetas = { 0.02, 0.045, 0.10, 0.17 };

        sealed class CarryForward : IForwardCurve
        {
            public double Forward(double t) => Spot * Math.Exp((Rate - Dividend) * t);
        }

        static LocalVolatilitySurface Local() => new LocalVolatilitySurface(
            new SsviVolatilitySurface(new CarryForward(), Parameters, Pillars, Thetas, SsviThetaInterpolation.MonotoneCubic));

        /// <summary>w(t, k) = sigma^2 t, a Black-Scholes smile: local volatility sigma everywhere.</summary>
        sealed class FlatSurface : VolatilitySurface
        {
            readonly double _sigma;
            public FlatSurface(double sigma) : base(new CarryForward()) { _sigma = sigma; }
            public override ITotalVarianceSlice Slice(double t) => new FlatSlice(_sigma * _sigma * t);

            readonly struct FlatSlice : ITotalVarianceSlice
            {
                readonly double _w;
                public FlatSlice(double w) { _w = w; }
                public double TotalVariance(double k) => _w;
                public double TotalVarianceDerivative(double k) => 0.0;
                public double TotalVarianceSecondDerivative(double k) => 0.0;
            }
        }

        static double[] Times(int steps, double horizon)
        {
            var t = new double[steps + 1];
            for (int i = 0; i <= steps; i++) t[i] = horizon * i / steps;
            return t;
        }

        /// <summary>Direct local volatility at row <paramref name="row"/> (the table's evaluation time) and log-spot lnS.</summary>
        static double Direct(LocalVolatilitySurface local, LocalVolatilityTable table, int row, double lnS) =>
            Math.Sqrt(local.Evaluate(table.EvaluationTime(row),
                lnS - Math.Log(local.ImpliedSurface.Forwards.Forward(table.EvaluationTime(row)))).LocalVariance);

        [Fact]
        public void NodesAreTheSurfaceLocalVolatilityAtTheMidpointOfEachStep()
        {
            // Each node is sqrt of the same floored local variance LocalVolatility(t, S) returns, with S = exp(lnS): the only
            // difference is the exp/log round trip of the level (about 1e-16 on k, amplified by a derivative of order 10),
            // so a relative 1e-12 tolerance is generous.
            var local = Local();
            double[] times = Times(60, 3.0);
            var table = LocalVolatilityTable.Build(local, times);
            Assert.Equal(60, table.RowCount);
            Assert.Equal(LocalVolatilityTable.DefaultNodeCount, table.NodeCount);
            Assert.Equal(60 * table.NodeCount, table.Values.Length);
            foreach (int row in new[] { 0, 1, 17, 30, 59 })
            {
                Assert.Equal(0.5 * (times[row] + times[row + 1]), table.EvaluationTime(row), 14);
                for (int node = 0; node < table.NodeCount; node += 37)
                {
                    double level = Math.Exp(table.LogSpot(node));
                    Close(local.LocalVolatility(table.EvaluationTime(row), level), table.Values[row * table.NodeCount + node], 1e-12, 0, $"row {row} node {node}");
                }
            }
        }

        [Fact]
        public void InterpolationErrorIsBelowTheSecondDerivativeBound()
        {
            // Between two nodes at distance h the linear interpolation error of a C^2 function is h^2 |sigma''(xi)| / 8 for some
            // xi in the interval. sigma'' is measured by the second difference of the direct surface with step h / 2 at the
            // ends and the middle of the interval, and the bound uses 1.5 times the largest (the margin covers the variation of
            // sigma'' across the interval; the SSVI local volatility is smooth at these scales). A coarse table (96 nodes) makes
            // the bound matter: the check is that error <= bound, and the two are of the same order (error > bound / 20).
            var local = Local();
            double[] times = Times(12, 3.0);
            foreach (int nodes in new[] { 96, LocalVolatilityTable.DefaultNodeCount })
            {
                var table = LocalVolatilityTable.Build(local, times, nodes);
                double h = table.Step, worstRatio = 0.0;
                foreach (int row in new[] { 1, 4, 8, 11 })
                    for (int node = 0; node < table.NodeCount - 1; node += 3)
                    {
                        double x0 = table.LogSpot(node), mid = x0 + 0.5 * h, x1 = x0 + h;
                        double sd = 0.0;
                        foreach (double x in new[] { x0, mid, x1 })
                            sd = Math.Max(sd, Math.Abs(CentralDifferences(y => Direct(local, table, row, y), x, 0.5 * h).Second));
                        double error = Math.Abs(table.Volatility(row, mid) - Direct(local, table, row, mid));
                        double bound = h * h / 8.0 * 1.5 * sd;
                        Assert.True(error <= bound + 1e-13, $"{nodes} nodes, row {row}, node {node}: error {error:E3} above bound {bound:E3}");
                        if (bound > 1e-9) worstRatio = Math.Max(worstRatio, error / bound);
                    }
                Assert.True(worstRatio > 0.05, $"{nodes} nodes: the error never gets within 20x of its bound ({worstRatio:E2}): the bound is vacuous");
            }
        }

        [Fact]
        public void IsFlatOutsideTheRange()
        {
            var local = Local();
            var table = LocalVolatilityTable.Build(local, Times(8, 3.0));
            for (int row = 0; row < table.RowCount; row++)
            {
                double first = table.Values[row * table.NodeCount], last = table.Values[row * table.NodeCount + table.NodeCount - 1];
                Assert.Equal(first, table.Volatility(row, table.LnSMin - 5.0));
                Assert.Equal(first, table.Volatility(row, double.NegativeInfinity));
                Assert.Equal(last, table.Volatility(row, table.LnSMax + 5.0));
                Assert.Equal(last, table.Volatility(row, double.PositiveInfinity));
            }
        }

        [Fact]
        public void FlatSurfaceGivesAConstantTable()
        {
            // w = sigma^2 t: sigma_loc = sigma at every node (LocalVolatilityTests checks the denominator is exactly 1); the
            // dw/dt central difference of a linear function is exact up to rounding (1e-12 relative).
            const double sigma = 0.27;
            var table = LocalVolatilityTable.Build(new LocalVolatilitySurface(new FlatSurface(sigma)), Times(20, 2.0));
            Assert.Equal(0, table.FlaggedNodeCount);
            foreach (double v in table.Values)
                Close(sigma, v, 1e-9, 0, "flat local volatility");
        }

        [Fact]
        public void DefaultRangeCoversTheForwardsPlusOrMinusSixAtTheMoneyStandardDeviations()
        {
            var local = Local();
            double[] times = Times(36, 3.0);
            var table = LocalVolatilityTable.Build(local, times);
            // Spot and the forward at every evaluation time are inside, with at least 6 ATM standard deviations of margin at the
            // horizon (the widest row sets the range).
            double theta = local.ImpliedSurface.TotalVariance(table.EvaluationTime(35), 0.0);
            double lnForwardLast = Math.Log(Spot) + (Rate - Dividend) * table.EvaluationTime(35);
            Close(lnForwardLast + 6.0 * Math.Sqrt(theta), table.LnSMax, 1e-12, 0, "upper end");
            Close(lnForwardLast - 6.0 * Math.Sqrt(theta), table.LnSMin, 1e-12, 0, "lower end");
            Assert.True(table.LnSMin < Math.Log(Spot) && table.LnSMax > Math.Log(Spot));
            Assert.Equal(0, table.FlaggedNodeCount); // arbitrage-free surface: no floor applied on the grid

            // A narrower request narrows the range, and the explicit-range overload takes it as given.
            var narrow = LocalVolatilityTable.Build(local, times, standardDeviations: 3.0);
            Assert.True(narrow.LnSMax < table.LnSMax && narrow.LnSMin > table.LnSMin);
            var explicitRange = LocalVolatilityTable.Build(local, times, 4.0, 5.0, 11);
            Assert.Equal(4.0, explicitRange.LnSMin);
            Assert.Equal(5.0, explicitRange.LnSMax);
            Assert.Equal(11, explicitRange.NodeCount);
            Close(0.1, explicitRange.Step, 1e-14, 0, "step");
        }

        [Fact]
        public void StepFractionMovesTheEvaluationTimeInsideTheStep()
        {
            var local = Local();
            double[] times = Times(10, 1.0);
            var end = LocalVolatilityTable.Build(local, times, 64, 6.0, 1.0);
            var start = LocalVolatilityTable.Build(local, times, 4.0, 5.5, 64, 0.0 + 0.25);
            for (int row = 0; row < 10; row++)
            {
                Close(times[row + 1], end.EvaluationTime(row), 1e-14, 0, "end of step");
                Close(times[row] + 0.25 * 0.1, start.EvaluationTime(row), 1e-14, 0, "quarter of the step");
            }
        }

        [Fact]
        public void RejectsInvalidInputs()
        {
            var local = Local();
            Assert.Throws<ArgumentNullException>(() => LocalVolatilityTable.Build(null!, Times(4, 1.0)));
            Assert.Throws<ArgumentNullException>(() => LocalVolatilityTable.Build(local, null!));
            Assert.Throws<ArgumentException>(() => LocalVolatilityTable.Build(local, new[] { 0.0 }));
            Assert.Throws<ArgumentException>(() => LocalVolatilityTable.Build(local, new[] { 0.0, 0.5, 0.5 }));
            Assert.Throws<ArgumentException>(() => LocalVolatilityTable.Build(local, new[] { -0.1, 0.5 }));
            Assert.Throws<ArgumentException>(() => LocalVolatilityTable.Build(local, new[] { 0.0, double.PositiveInfinity }));
            Assert.Throws<ArgumentException>(() => LocalVolatilityTable.Build(local, new[] { 0.0, 0.5 }, stepFraction: 0.0)); // t = 0 has no local volatility
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalVolatilityTable.Build(local, Times(4, 1.0), stepFraction: 1.5));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalVolatilityTable.Build(local, Times(4, 1.0), nodeCount: 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalVolatilityTable.Build(local, Times(4, 1.0), standardDeviations: 0.0));
            Assert.Throws<ArgumentException>(() => LocalVolatilityTable.Build(local, Times(4, 1.0), 5.0, 5.0));
            var table = LocalVolatilityTable.Build(local, Times(4, 1.0), 16);
            Assert.Throws<ArgumentOutOfRangeException>(() => table.Volatility(4, 4.5));
            Assert.Throws<ArgumentOutOfRangeException>(() => table.Volatility(0, double.NaN));
            // A start at t_0 > 0 with a zero fraction is fine: the first evaluation time is t_0.
            var late = LocalVolatilityTable.Build(local, new[] { 0.25, 0.5, 1.0 }, stepFraction: 0.0);
            Assert.Equal(0.25, late.EvaluationTime(0));
        }

        [Fact]
        public void ExposesTheFloorsAppliedOnTheGrid()
        {
            // A surface with calendar arbitrage (total variance decreasing in t at fixed k: theta falls from 0.10 to 0.06, so
            // dw/dt < 0 between the pillars) is floored, and the table says how many nodes were affected.
            var arbitrage = new SsviVolatilitySurface(new CarryForward(), Parameters, new[] { 0.5, 1.0, 2.0 }, new[] { 0.05, 0.10, 0.06 });
            var table = LocalVolatilityTable.Build(new LocalVolatilitySurface(arbitrage), Times(24, 2.0));
            Assert.True(table.FlaggedNodeCount > 0);
            foreach (double v in table.Values)
                Assert.True(double.IsFinite(v) && v >= 0.0);
        }
    }
}
