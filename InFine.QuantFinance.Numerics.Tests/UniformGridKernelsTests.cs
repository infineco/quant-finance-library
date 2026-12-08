using System;
using InFine.QuantFinance.Numerics;
using Xunit;

namespace InFine.QuantFinance.Numerics.Tests
{
    /// <summary>Linear interpolation on a uniform grid with flat extrapolation, against exact values and the textbook error bound.</summary>
    public class UniformGridKernelsTests
    {
        private static double[] Tabulate(Func<double, double> f, double origin, double step, int count)
        {
            var values = new double[count];
            for (int j = 0; j < count; j++)
                values[j] = f(origin + j * step);
            return values;
        }

        [Fact]
        public void ReproducesTheNodeValuesAndIsExactForLinearData()
        {
            // Linear data is reproduced exactly by linear interpolation; the only error is the rounding of u = (x - origin) / h
            // and of the convex combination: a few ulp of the values (here at most 1e-13 for values of order 10).
            const double origin = -1.3, step = 0.07;
            const int count = 41;
            double[] values = Tabulate(x => 3.0 * x + 2.0, origin, step, count);
            for (int j = 0; j < count; j++)
                Assert.InRange(UniformGridKernels.LinearFlat(values, 0, count, origin, 1.0 / step, origin + j * step), values[j] - 1e-13, values[j] + 1e-13);
            for (int s = 0; s < 1000; s++)
            {
                double x = origin + (count - 1) * step * s / 999.0;
                Assert.InRange(UniformGridKernels.LinearFlat(values, 0, count, origin, 1.0 / step, x), 3.0 * x + 2.0 - 1e-13, 3.0 * x + 2.0 + 1e-13);
            }
        }

        [Fact]
        public void ErrorBetweenNodesIsBelowTheSecondDerivativeBound()
        {
            // f = sin: |f''| <= 1, so the interpolation error is at most h^2 / 8 (plus rounding, 1e-15). The bound is sharp at
            // mid-points near the crest, so we also check the error is not far below it (within a factor 2 at the worst point).
            const double origin = 0.0, step = 0.05;
            const int count = 101;
            double[] values = Tabulate(Math.Sin, origin, step, count);
            double bound = step * step / 8.0, worst = 0.0;
            for (int s = 0; s < 5000; s++)
            {
                double x = origin + (count - 1) * step * s / 4999.0;
                double error = Math.Abs(UniformGridKernels.LinearFlat(values, 0, count, origin, 1.0 / step, x) - Math.Sin(x));
                Assert.True(error <= bound + 1e-15, $"x = {x}: error {error:E3} above h^2/8 = {bound:E3}");
                worst = Math.Max(worst, error);
            }
            Assert.True(worst > 0.5 * bound, $"worst error {worst:E3} is suspiciously far below the bound {bound:E3}");
        }

        [Fact]
        public void IsFlatOutsideTheGridWhateverTheDistance()
        {
            double[] values = { 0.4, 0.1, 0.3, 0.9, 0.2 };
            const double origin = 2.0, inverseStep = 4.0;
            foreach (double x in new[] { 1.99, 0.0, -1e10, -1e300, double.NegativeInfinity })
                Assert.Equal(0.4, UniformGridKernels.LinearFlat(values, 0, 5, origin, inverseStep, x));
            foreach (double x in new[] { 3.0, 3.01, 50.0, 1e10, 1e300, double.PositiveInfinity })
                Assert.Equal(0.2, UniformGridKernels.LinearFlat(values, 0, 5, origin, inverseStep, x));
        }

        [Fact]
        public void ReadsOnlyItsOwnRowOfAFlatArray()
        {
            // Two rows of 3 nodes: reading row 0 or row 1 never mixes them, also at the end nodes and beyond (the clamps
            // must not reach into the neighbouring row).
            double[] values = { 1.0, 2.0, 3.0, 10.0, 20.0, 30.0 };
            foreach (double x in new[] { -5.0, 0.0, 0.25, 0.5, 1.0, 1.75, 2.0, 7.0 })
            {
                double u = Math.Min(Math.Max(x, 0.0), 2.0);
                Assert.Equal(1.0 + u, UniformGridKernels.LinearFlat(values, 0, 3, 0.0, 1.0, x), 14);
                Assert.Equal(10.0 * (1.0 + u), UniformGridKernels.LinearFlat(values, 3, 3, 0.0, 1.0, x), 13);
            }
        }

        [Fact]
        public void WorksWithTwoNodes()
        {
            double[] values = { 5.0, 9.0 };
            Assert.Equal(7.0, UniformGridKernels.LinearFlat(values, 0, 2, 1.0, 0.5, 2.0), 14);
            Assert.Equal(5.0, UniformGridKernels.LinearFlat(values, 0, 2, 1.0, 0.5, 1.0));
            Assert.Equal(9.0, UniformGridKernels.LinearFlat(values, 0, 2, 1.0, 0.5, 3.0));
            Assert.Equal(9.0, UniformGridKernels.LinearFlat(values, 0, 2, 1.0, 0.5, 4.0));
        }
    }
}
