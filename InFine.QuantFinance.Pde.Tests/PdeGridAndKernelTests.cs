using System;
using InFine.QuantFinance.Numerics;
using Xunit;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// The grid builder and the allocation-free per-step kernels on their own, against identities that hold exactly (the
    /// three-point stencils are exact on quadratics in log-spot, the cubic interpolation on cubics) so the tolerances are
    /// rounding errors, not discretisation errors.
    /// </summary>
    public class PdeGridAndKernelTests
    {
        private static readonly double Lo = Math.Log(20.0);
        private static readonly double Hi = Math.Log(500.0);

        // ---- grid ----

        [Fact]
        public void WithoutPointsTheGridIsUniform()
        {
            var grid = PdeGrid.Create(0.0, 2.0, 11, null, 0.1);
            Assert.Equal(11, grid.Size);
            Assert.Equal(0.0, grid.LogSpots[0]);
            Assert.Equal(2.0, grid.LogSpots[10]);
            for (var i = 0; i < 10; i++) Approx.Close(0.2, grid.Dplus[i], 1e-14, $"spacing {i}");
        }

        [Fact]
        public void RequiredPointsAreNodesAndTheGridIsConcentratedAroundEveryPoint()
        {
            var points = new[]
            {
                new GridPoint(Math.Log(80.0), true), new GridPoint(Math.Log(100.0), true), new GridPoint(Math.Log(130.0), false),
            };
            var grid = PdeGrid.Create(Lo, Hi, 200, points, 0.1);
            Assert.Equal(200, grid.Size);
            Assert.Equal(Lo, grid.LogSpots[0]);
            Assert.Equal(Hi, grid.LogSpots[199]);
            Assert.True(grid.IndexOf(Math.Log(80.0)) > 0);
            Assert.True(grid.IndexOf(Math.Log(100.0)) > 0);
            var x = grid.LogSpots.ToArray();
            var s = grid.Spots.ToArray();
            for (var i = 0; i < x.Length; i++) Approx.Close(Math.Exp(x[i]), s[i], 1e-12 * s[i], $"spot {i}");
            for (var i = 0; i < 199; i++)
            {
                Assert.True(x[i + 1] > x[i], $"nodes not increasing at {i}");
                Assert.Equal(x[i + 1] - x[i], grid.Dplus[i], 12);
                Assert.Equal(x[i + 1] - x[i], grid.Dminus[i + 1], 12);
            }
            // concentration is mild at the default density 0.1 with three points sharing 200 nodes: measured spacing 0.58 of the
            // uniform one at the 80 point, bound 0.7
            var uniform = (Hi - Lo) / 199.0;
            foreach (var p in points)
            {
                var spacing = Math.Min(Spacing(grid, p.LogSpot), uniform);
                Assert.True(spacing < 0.7 * uniform, $"spacing {spacing} near {Math.Exp(p.LogSpot)} not concentrated (uniform {uniform})");
            }
            // far from every point the nodes are sparser than uniform
            Assert.True(grid.Dplus[198] > 1.5 * uniform, $"last spacing {grid.Dplus[198]}");
        }

        private static double Spacing(PdeGrid grid, double at)
        {
            var x = grid.LogSpots;
            var best = 0;
            for (var i = 1; i < x.Length; i++)
            {
                if (Math.Abs(x[i] - at) < Math.Abs(x[best] - at)) best = i;
            }
            return best < x.Length - 1 ? grid.Dplus[best] : grid.Dminus[best];
        }

        [Fact]
        public void OnePointGridIsTheNumericsConcentratingMesher()
        {
            var point = Math.Log(100.0);
            var grid = PdeGrid.Create(Lo, Hi, 150, new[] { new GridPoint(point, true) }, 0.1);
            var mesher = Fdm1dMesher.Concentrating(Lo, Hi, 150, point, 0.1, true);
            for (var i = 0; i < 150; i++) Assert.Equal(mesher.Locations[i], grid.LogSpots[i]);
        }

        [Fact]
        public void PointsOutsideTheIntervalAreIgnoredAndCloseOnesAreMerged()
        {
            var outside = PdeGrid.Create(Lo, Hi, 100, new[] { new GridPoint(Hi + 1.0, true), new GridPoint(Lo - 1.0, false) }, 0.1);
            var uniform = PdeGrid.Create(Lo, Hi, 100, null, 0.1);
            for (var i = 0; i < 100; i++) Assert.Equal(uniform.LogSpots[i], outside.LogSpots[i]);
            var merged = PdeGrid.Create(Lo, Hi, 100,
                new[] { new GridPoint(Math.Log(100.0), false), new GridPoint(Math.Log(100.0) + 1e-14, true), new GridPoint(Math.Log(100.0), false) }, 0.1);
            Assert.True(merged.IndexOf(Math.Log(100.0) + 1e-14) >= 0 || merged.IndexOf(Math.Log(100.0)) >= 0);
        }

        [Fact]
        public void GridArgumentsAreValidated()
        {
            Assert.Throws<ArgumentException>(() => PdeGrid.Create(1.0, 1.0, 10, null, 0.1));
            Assert.Throws<ArgumentException>(() => PdeGrid.Create(2.0, 1.0, 10, null, 0.1));
            Assert.Throws<ArgumentException>(() => PdeGrid.Create(0.0, double.NaN, 10, null, 0.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => PdeGrid.Create(0.0, 1.0, 3, null, 0.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => PdeGrid.Create(0.0, 1.0, 10, null, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => PdeGrid.Create(0.0, 1.0, 10, null, double.NaN));
        }

        // ---- kernels ----

        private static (double[] X, double[] S, double[] Dp, double[] Dm) Nodes()
        {
            var grid = PdeGrid.Create(Lo, Hi, 60, new[] { new GridPoint(Math.Log(100.0), true), new GridPoint(Math.Log(150.0), false) }, 0.15);
            var n = grid.Size;
            var dp = new double[n];
            var dm = new double[n];
            for (var i = 0; i < n; i++)
            {
                dp[i] = i < n - 1 ? grid.Dplus[i] : double.NaN;
                dm[i] = i > 0 ? grid.Dminus[i] : double.NaN;
            }
            return (grid.LogSpots.ToArray(), grid.Spots.ToArray(), dp, dm);
        }

        [Fact]
        public void OperatorIsExactOnQuadraticsInLogSpotOnANonUniformGrid()
        {
            // L V = a V_xx + (r - q - a) V_x - r V with a = sigma^2 / 2; the three-point stencils on non-uniform nodes are
            // exact for V = x and V = x^2 in the interior rows, so the rows reproduce the analytic L V to rounding.
            var (x, s, dp, dm) = Nodes();
            var n = x.Length;
            const double rate = 0.04;
            const double yield = 0.015;
            var sigma = new double[n];
            for (var i = 0; i < n; i++) sigma[i] = 0.2 + 0.1 * Math.Sin(x[i]);
            var lower = new double[n];
            var diagonal = new double[n];
            var upper = new double[n];
            FdmKernels.AssembleOperator(s, dp, dm, sigma, rate, yield, n, false, false, lower, diagonal, upper);
            for (var i = 1; i < n - 1; i++)
            {
                var a = 0.5 * sigma[i] * sigma[i];
                var linear = lower[i] * x[i - 1] + diagonal[i] * x[i] + upper[i] * x[i + 1];
                Approx.Close((rate - yield - a) - rate * x[i], linear, 1e-9, $"V = x, row {i}");
                var square = lower[i] * x[i - 1] * x[i - 1] + diagonal[i] * x[i] * x[i] + upper[i] * x[i + 1] * x[i + 1];
                Approx.Close(2.0 * a + (rate - yield - a) * 2.0 * x[i] - rate * x[i] * x[i], square, 1e-8, $"V = x^2, row {i}");
            }
        }

        [Fact]
        public void FreeBoundaryRowsAreExactOnLinearInSpotAndDirichletRowsAreZero()
        {
            // At a free end the closure is zero gamma in S: V = S gives L V = (r - q) S - r S = -q S exactly.
            var (x, s, dp, dm) = Nodes();
            var n = x.Length;
            const double rate = 0.04;
            const double yield = 0.015;
            var sigma = new double[n];
            for (var i = 0; i < n; i++) sigma[i] = 0.3;
            var lower = new double[n];
            var diagonal = new double[n];
            var upper = new double[n];
            FdmKernels.AssembleOperator(s, dp, dm, sigma, rate, yield, n, false, false, lower, diagonal, upper);
            Approx.Close(-yield * s[0], diagonal[0] * s[0] + upper[0] * s[1], 1e-12, "first row");
            Approx.Close(-yield * s[n - 1], lower[n - 1] * s[n - 2] + diagonal[n - 1] * s[n - 1], 1e-12, "last row");
            FdmKernels.AssembleOperator(s, dp, dm, sigma, rate, yield, n, true, true, lower, diagonal, upper);
            Assert.Equal(0.0, lower[0] + diagonal[0] + upper[0]);
            Assert.Equal(0.0, lower[n - 1] + diagonal[n - 1] + upper[n - 1]);
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(0.5)]
        public void ThetaStepOnADiscountingOperatorIsTheScalarThetaFormula(double theta)
        {
            // With sigma = 0 and q = r (no drift) L V = -r V for V constant, in every row (free ends included), so one step
            // multiplies the constant by (1 - (1 - theta) r dt) / (1 + theta r dt).
            var (x, s, dp, dm) = Nodes();
            var n = x.Length;
            const double rate = 0.05;
            const double dt = 0.1;
            var sigma = new double[n];
            double[] Fresh() => new double[n];
            var le = Fresh(); var de = Fresh(); var ue = Fresh();
            var li = Fresh(); var di = Fresh(); var ui = Fresh();
            FdmKernels.AssembleOperator(s, dp, dm, sigma, rate, rate, n, false, false, le, de, ue);
            FdmKernels.AssembleOperator(s, dp, dm, sigma, rate, rate, n, false, false, li, di, ui);
            var values = new double[n];
            for (var i = 0; i < n; i++) values[i] = 3.0;
            var status = FdmKernels.ThetaStep(dt, theta, le, de, ue, li, di, ui, values, Fresh(), Fresh(), n, false, 0.0, false, 0.0);
            Assert.Equal(0, status);
            var expected = 3.0 * (1.0 - (1.0 - theta) * rate * dt) / (1.0 + theta * rate * dt);
            for (var i = 0; i < n; i++) Approx.Close(expected, values[i], 1e-13, $"node {i}");
        }

        [Fact]
        public void ThetaStepImposesDirichletValuesAndReportsASingularMatrix()
        {
            var (x, s, dp, dm) = Nodes();
            var n = x.Length;
            var sigma = new double[n];
            for (var i = 0; i < n; i++) sigma[i] = 0.25;
            var le = new double[n]; var de = new double[n]; var ue = new double[n];
            var li = new double[n]; var di = new double[n]; var ui = new double[n];
            FdmKernels.AssembleOperator(s, dp, dm, sigma, 0.03, 0.0, n, true, true, le, de, ue);
            FdmKernels.AssembleOperator(s, dp, dm, sigma, 0.03, 0.0, n, true, true, li, di, ui);
            var values = new double[n];
            for (var i = 0; i < n; i++) values[i] = 1.0;
            var status = FdmKernels.ThetaStep(0.05, 1.0, le, de, ue, li, di, ui, values, new double[n], new double[n], n, true, 7.0, true, -2.0);
            Assert.Equal(0, status);
            Assert.Equal(7.0, values[0]);
            Assert.Equal(-2.0, values[n - 1]);

            // singular matrix: theta dt L = I on the diagonal makes I - theta dt L zero (L = -1, dt = -1 is not allowed, so use
            // L = +1 with dt = 1: I - L = 0)
            for (var i = 0; i < n; i++) { li[i] = 0.0; ui[i] = 0.0; di[i] = 1.0; le[i] = 0.0; ue[i] = 0.0; de[i] = 0.0; }
            var singular = FdmKernels.ThetaStep(1.0, 1.0, le, de, ue, li, di, ui, values, new double[n], new double[n], n, false, 0.0, false, 0.0);
            Assert.NotEqual(0, singular);
        }

        [Fact]
        public void CubicInterpolationIsExactOnCubicsWithItsDerivatives()
        {
            var x = new[] { 0.0, 0.3, 0.45, 1.0, 1.2, 1.9, 2.0, 3.1, 3.5, 4.0 };
            var v = new double[x.Length];
            double F(double t) => 1.0 - 2.0 * t + 0.5 * t * t + 0.25 * t * t * t;
            for (var i = 0; i < x.Length; i++) v[i] = F(x[i]);
            foreach (var q in new[] { 0.0, 0.1, 0.4, 0.9, 1.5, 1.95, 2.6, 3.3, 3.9, 4.0, -0.2, 4.3 })
            {
                FdmKernels.InterpolateCubic(x, v, x.Length, q, out var value, out var slope, out var curvature);
                Approx.Close(F(q), value, 1e-11, $"value at {q}");
                Approx.Close(-2.0 + q + 0.75 * q * q, slope, 1e-10, $"slope at {q}");
                Approx.Close(1.0 + 1.5 * q, curvature, 1e-9, $"curvature at {q}");
            }
        }

        [Fact]
        public void DividendShiftsTheValueFunctionAndExtrapolatesLinearlyAtFreeEnds()
        {
            // V(S) = S: after a dividend of cash D and fraction y, V(t-, S) = V(t+, S (1 - y) - D) = S (1 - y) - D. The cubic
            // interpolation of exp(x) is exact to about h^4, and where S' falls below the grid the linear extrapolation is
            // exact for this V; S' is floored at 0 (value 0 there).
            var (x, s, _, _) = Nodes();
            var n = x.Length;
            var values = (double[])s.Clone();
            var work = new double[n];
            FdmKernels.ApplyDividend(s, x, n, values, work, 3.0, 0.02, false, false);
            for (var i = 0; i < n; i++)
                Approx.Close(Math.Max(s[i] * 0.98 - 3.0, 0.0), values[i], 1e-5 * Math.Max(1.0, s[i]), $"node {i}, S = {s[i]}");
        }

        [Fact]
        public void DividendBeyondADirichletEndTakesTheBoundaryValue()
        {
            var (x, s, _, _) = Nodes();
            var n = x.Length;
            var values = new double[n];
            for (var i = 0; i < n; i++) values[i] = 10.0 + i;
            var work = new double[n];
            // a dividend larger than the lowest nodes' spot: S' below s[0] for the first nodes
            FdmKernels.ApplyDividend(s, x, n, values, work, s[3], 0.0, true, true);
            for (var i = 0; i <= 3; i++) Assert.Equal(10.0, values[i]);
        }

        [Fact]
        public void ExerciseProjectionTakesTheLargerValue()
        {
            var values = new[] { 1.0, 5.0, 2.0, 0.0 };
            FdmKernels.ProjectExercise(values, new[] { 3.0, 4.0, 2.0, 0.5 }, 4);
            Assert.Equal(new[] { 3.0, 5.0, 2.0, 0.5 }, values);
        }

        [Fact]
        public void KnockOutHandlesBothSidesAndHalvesTheBarrierNode()
        {
            var up = new[] { 1.0, 2.0, 3.0, 4.0, 5.0 };
            FdmKernels.ApplyKnockOut(up, 5, 2, true, 0.5);
            Assert.Equal(new[] { 1.0, 2.0, 1.75, 0.5, 0.5 }, up);
            var down = new[] { 1.0, 2.0, 3.0, 4.0, 5.0 };
            FdmKernels.ApplyKnockOut(down, 5, 2, false, 0.0);
            Assert.Equal(new[] { 0.0, 0.0, 1.5, 4.0, 5.0 }, down);
        }
    }
}
