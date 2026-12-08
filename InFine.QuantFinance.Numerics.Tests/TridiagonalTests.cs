using System;
using InFine.QuantFinance.Numerics;
using Xunit;

namespace InFine.QuantFinance.Numerics.Tests
{
    /// <summary>Thomas algorithm and tridiagonal product against a dense QR solve, closed forms and exact identities.</summary>
    public class TridiagonalTests
    {
        /// <summary>
        /// Random strictly diagonally dominant system: off-diagonals in [-1, 1], diagonal = |l| + |u| + 1 + U[0, 1) with the sign
        /// of a coin flip, so every row has a margin of at least 1 over its off-diagonal sum (infinity-norm condition number
        /// below about 10). Returns host-layout arrays (off-diagonals of n - 1 entries).
        /// </summary>
        private static void RandomDominant(int n, int seed, out double[] lower, out double[] diagonal, out double[] upper, out double[] rhs)
        {
            var rng = new Random(seed);
            lower = new double[n - 1];
            upper = new double[n - 1];
            diagonal = new double[n];
            rhs = new double[n];
            for (int i = 0; i < n - 1; i++)
            {
                lower[i] = rng.NextDouble() * 2.0 - 1.0;
                upper[i] = rng.NextDouble() * 2.0 - 1.0;
            }
            for (int i = 0; i < n; i++)
            {
                double off = (i > 0 ? Math.Abs(lower[i - 1]) : 0.0) + (i < n - 1 ? Math.Abs(upper[i]) : 0.0);
                diagonal[i] = (off + 1.0 + rng.NextDouble()) * (rng.Next(2) == 0 ? 1.0 : -1.0);
                rhs[i] = rng.NextDouble() * 2.0 - 1.0;
            }
        }

        private static double[,] Dense(double[] lower, double[] diagonal, double[] upper)
        {
            int n = diagonal.Length;
            var a = new double[n, n];
            for (int i = 0; i < n; i++)
            {
                a[i, i] = diagonal[i];
                if (i < n - 1)
                {
                    a[i, i + 1] = upper[i];
                    a[i + 1, i] = lower[i];
                }
            }
            return a;
        }

        private static double MaxAbsDiff(double[] a, double[] b)
        {
            Assert.Equal(a.Length, b.Length);
            double m = 0.0;
            for (int i = 0; i < a.Length; i++) m = Math.Max(m, Math.Abs(a[i] - b[i]));
            return m;
        }

        [Theory]
        [InlineData(1, 11)]
        [InlineData(2, 12)]
        [InlineData(3, 13)]
        [InlineData(50, 14)]
        [InlineData(1000, 15)]
        public void SolveMatchesDenseQrSolve(int n, int seed)
        {
            RandomDominant(n, seed, out var lower, out var diagonal, out var upper, out var rhs);
            double[] x = Tridiagonal.Solve(lower, diagonal, upper, rhs);
            double[] reference = new QrDecomposition(Dense(lower, diagonal, upper)).Solve(rhs);
            // Both solvers are backward stable on this well-conditioned matrix (condition number below ~10), so each has a
            // forward error of a few n eps at worst; entries of x are O(1). 1e-12 leaves a wide margin up to n = 1000
            // (n eps = 2e-13) while still catching any algebraic slip, which would show at 1e-3 or more.
            Assert.True(MaxAbsDiff(x, reference) < 1e-12, $"n={n}: max difference {MaxAbsDiff(x, reference):E3}");
        }

        [Fact]
        public void SolveOneDimensionalPoissonMatchesAnalyticSolution()
        {
            // -u'' = 1 on (0, 1), u(0) = u(1) = 0: u(x) = x (1 - x) / 2. The second difference is exact on a quadratic, so the
            // discrete solution of tridiag(-1, 2, -1) u / h^2 = 1 equals u at the nodes up to rounding only.
            int n = 99;
            double h = 1.0 / (n + 1);
            var lower = new double[n - 1];
            var upper = new double[n - 1];
            var diagonal = new double[n];
            var rhs = new double[n];
            Array.Fill(lower, -1.0 / (h * h));
            Array.Fill(upper, -1.0 / (h * h));
            Array.Fill(diagonal, 2.0 / (h * h));
            Array.Fill(rhs, 1.0);
            double[] x = Tridiagonal.Solve(lower, diagonal, upper, rhs);
            for (int i = 0; i < n; i++)
            {
                double xi = (i + 1) * h;
                // The condition number of this matrix is about (n + 1)^2 / 1.2 = 8e3, so the worst-case error is
                // eps * cond * |u| ~ 1e-13 on the O(0.1) solution; 5e-12 (xunit's 11 decimals) leaves a factor 50.
                Assert.Equal(xi * (1.0 - xi) / 2.0, x[i], 11);
            }
        }

        [Fact]
        public void SolvePoissonEigenvectorGivesVectorOverEigenvalue()
        {
            // tridiag(-1, 2, -1) v = lambda v with v_j = sin(j k pi / (n + 1)), lambda = 2 - 2 cos(k pi / (n + 1)).
            int n = 60, k = 3;
            double theta = k * Math.PI / (n + 1);
            double lambda = 2.0 - 2.0 * Math.Cos(theta);
            var lower = new double[n - 1];
            var upper = new double[n - 1];
            var diagonal = new double[n];
            Array.Fill(lower, -1.0);
            Array.Fill(upper, -1.0);
            Array.Fill(diagonal, 2.0);
            var v = new double[n];
            var expected = new double[n];
            for (int j = 0; j < n; j++)
            {
                v[j] = Math.Sin((j + 1) * theta);
                expected[j] = v[j] / lambda;
            }
            double[] x = Tridiagonal.Solve(lower, diagonal, upper, v);
            // lambda = 0.0088 so the condition number is about 1.5e3 for this right-hand side; error ~ cond * eps * |x| = 1e-12.
            Assert.True(MaxAbsDiff(x, expected) < 1e-10 * (1.0 / lambda), $"max difference {MaxAbsDiff(x, expected):E3}");
        }

        [Fact]
        public void MultiplyMatchesHandComputedProduct()
        {
            // [[2, 1, 0], [-1, 3, 4], [0, 5, 6]] * [1, 2, 3]^T = [4, 17, 28]^T
            double[] r = Tridiagonal.Multiply(new[] { -1.0, 5.0 }, new[] { 2.0, 3.0, 6.0 }, new[] { 1.0, 4.0 }, new[] { 1.0, 2.0, 3.0 });
            Assert.Equal(new[] { 4.0, 17.0, 28.0 }, r);
            Assert.Equal(new[] { 6.0 }, Tridiagonal.Multiply(Array.Empty<double>(), new[] { 2.0 }, Array.Empty<double>(), new[] { 3.0 }));
        }

        [Theory]
        [InlineData(2, 21)]
        [InlineData(7, 22)]
        [InlineData(200, 23)]
        public void MultiplyMatchesDenseProduct(int n, int seed)
        {
            RandomDominant(n, seed, out var lower, out var diagonal, out var upper, out var x);
            double[,] a = Dense(lower, diagonal, upper);
            var expected = new double[n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    expected[i] += a[i, j] * x[j];
            // Each row sums at most three products; the tridiagonal and dense sums add the same non-zero terms in the same
            // order (zeros are exact), so the results agree to the last bit; 1e-15 allows one rounding of slack.
            Assert.True(MaxAbsDiff(Tridiagonal.Multiply(lower, diagonal, upper, x), expected) < 1e-15);
        }

        [Theory]
        [InlineData(1, 31)]
        [InlineData(5, 32)]
        [InlineData(1000, 33)]
        public void MultiplyThenSolveRecoversTheVector(int n, int seed)
        {
            RandomDominant(n, seed, out var lower, out var diagonal, out var upper, out var x);
            double[] b = Tridiagonal.Multiply(lower, diagonal, upper, x);
            double[] back = Tridiagonal.Solve(lower, diagonal, upper, b);
            // Condition number below ~10 and entries O(1): error of a few eps; 1e-12 covers n = 1000 comfortably.
            Assert.True(MaxAbsDiff(back, x) < 1e-12, $"n={n}: {MaxAbsDiff(back, x):E3}");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void KernelsHonourOffsetAndStrideInBatchedLayouts(bool interleaved)
        {
            // Three systems of different content, stored either interleaved (system s at offset s, stride 3: coalesced GPU
            // layout) or back to back (offset s * n, stride 1). Slots not belonging to the system must stay untouched.
            const int n = 6, batch = 3;
            var systems = new double[batch][][];
            for (int s = 0; s < batch; s++)
            {
                RandomDominant(n, 100 + s, out var l, out var d, out var u, out var b);
                systems[s] = new[] { l, d, u, b };
            }
            const double sentinel = -777.0;
            int total = n * batch;
            double[] lowerAll = Filled(total, sentinel), diagAll = Filled(total, sentinel), upperAll = Filled(total, sentinel),
                rhsAll = Filled(total, sentinel), xAll = Filled(total, sentinel), scratchAll = Filled(total, sentinel),
                prodAll = Filled(total, sentinel);
            int stride = interleaved ? batch : 1;
            for (int s = 0; s < batch; s++)
            {
                int offset = interleaved ? s : s * n;
                for (int i = 0; i < n; i++)
                {
                    int k = offset + i * stride;
                    // kernel layout: lower[i] is the entry (i, i - 1), upper[i] the entry (i, i + 1), unused ends left as sentinel
                    if (i > 0) lowerAll[k] = systems[s][0][i - 1];
                    diagAll[k] = systems[s][1][i];
                    if (i < n - 1) upperAll[k] = systems[s][2][i];
                    rhsAll[k] = systems[s][3][i];
                }
            }
            for (int s = 0; s < batch; s++)
            {
                int offset = interleaved ? s : s * n;
                Assert.Equal(0, TridiagonalKernels.Solve(lowerAll, diagAll, upperAll, rhsAll, xAll, scratchAll, n, offset, stride));
                TridiagonalKernels.Multiply(lowerAll, diagAll, upperAll, rhsAll, prodAll, n, offset, stride);
            }
            for (int s = 0; s < batch; s++)
            {
                int offset = interleaved ? s : s * n;
                double[] expectedX = Tridiagonal.Solve(systems[s][0], systems[s][1], systems[s][2], systems[s][3]);
                double[] expectedProduct = Tridiagonal.Multiply(systems[s][0], systems[s][1], systems[s][2], systems[s][3]);
                for (int i = 0; i < n; i++)
                {
                    int k = offset + i * stride;
                    // The same operations in the same order: results are bit-identical to the contiguous host path.
                    Assert.Equal(expectedX[i], xAll[k]);
                    Assert.Equal(expectedProduct[i], prodAll[k]);
                }
            }
            // every array is fully covered by the three systems, so only the unused lower[0] / upper[n-1] entries and the
            // inputs may differ from the sentinel; check the inputs were not overwritten.
            for (int s = 0; s < batch; s++)
            {
                int offset = interleaved ? s : s * n;
                Assert.Equal(sentinel, lowerAll[offset]);
                Assert.Equal(sentinel, upperAll[offset + (n - 1) * stride]);
                for (int i = 0; i < n; i++) Assert.Equal(systems[s][3][i], rhsAll[offset + i * stride]);
            }
        }

        [Fact]
        public void KernelSolveOnlyTouchesItsOwnSlots()
        {
            // One system of 4 inside a longer buffer with offset 2 and stride 3: indices 2, 5, 8, 11.
            const double sentinel = -777.0;
            var lower = Filled(14, sentinel);
            var diagonal = Filled(14, sentinel);
            var upper = Filled(14, sentinel);
            var rhs = Filled(14, sentinel);
            var x = Filled(14, sentinel);
            var scratch = Filled(14, sentinel);
            int[] idx = { 2, 5, 8, 11 };
            // [[4, 1, 0, 0], [1, 4, 1, 0], [0, 1, 4, 1], [0, 0, 1, 4]] x = [5, 6, 6, 5] -> x = [1, 1, 1, 1]
            for (int i = 0; i < 4; i++)
            {
                diagonal[idx[i]] = 4.0;
                if (i > 0) lower[idx[i]] = 1.0;
                if (i < 3) upper[idx[i]] = 1.0;
                rhs[idx[i]] = i == 0 || i == 3 ? 5.0 : 6.0;
            }
            Assert.Equal(0, TridiagonalKernels.Solve(lower, diagonal, upper, rhs, x, scratch, 4, 2, 3));
            for (int k = 0; k < 14; k++)
            {
                if (Array.IndexOf(idx, k) >= 0) Assert.Equal(1.0, x[k], 14);
                else
                {
                    Assert.Equal(sentinel, x[k]);
                    Assert.Equal(sentinel, scratch[k]);
                }
            }
        }

        [Fact]
        public void KernelSolveAllowsRhsToBeTheSolutionArray()
        {
            RandomDominant(40, 41, out var lower, out var diagonal, out var upper, out var rhs);
            double[] expected = Tridiagonal.Solve(lower, diagonal, upper, rhs);
            var l = new double[40];
            var u = new double[40];
            Array.Copy(lower, 0, l, 1, 39);
            Array.Copy(upper, 0, u, 0, 39);
            var inPlace = (double[])rhs.Clone();
            Assert.Equal(0, TridiagonalKernels.Solve(l, diagonal, u, inPlace, inPlace, new double[40], 40, 0, 1));
            Assert.Equal(expected, inPlace);
        }

        [Fact]
        public void KernelSolveReportsTheZeroPivotRow()
        {
            var scratch = new double[3];
            var x = new double[3];
            // Leading zero diagonal -> row 1 (1-based).
            Assert.Equal(1, TridiagonalKernels.Solve(new[] { 0.0, 1.0, 1.0 }, new[] { 0.0, 1.0, 1.0 }, new[] { 1.0, 1.0, 0.0 },
                new[] { 1.0, 1.0, 1.0 }, x, scratch, 3, 0, 1));
            // [[1, 1, 0], [1, 1, 1], [0, 1, 1]]: second pivot 1 - 1 * 1 = 0 -> row 2.
            Assert.Equal(2, TridiagonalKernels.Solve(new[] { 0.0, 1.0, 1.0 }, new[] { 1.0, 1.0, 1.0 }, new[] { 1.0, 1.0, 0.0 },
                new[] { 1.0, 1.0, 1.0 }, x, scratch, 3, 0, 1));
            // NaN pivot is reported too.
            Assert.Equal(1, TridiagonalKernels.Solve(new[] { 0.0 }, new[] { double.NaN }, new[] { 0.0 }, new[] { 1.0 }, new double[1], new double[1], 1, 0, 1));
        }

        [Fact]
        public void HostSolveValidatesArguments()
        {
            var d = new[] { 2.0, 2.0, 2.0 };
            var o = new[] { 1.0, 1.0 };
            var b = new[] { 1.0, 1.0, 1.0 };
            Assert.Throws<ArgumentNullException>(() => Tridiagonal.Solve(null!, d, o, b));
            Assert.Throws<ArgumentNullException>(() => Tridiagonal.Solve(o, null!, o, b));
            Assert.Throws<ArgumentNullException>(() => Tridiagonal.Solve(o, d, null!, b));
            Assert.Throws<ArgumentNullException>(() => Tridiagonal.Solve(o, d, o, null!));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Solve(Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>()));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Solve(new[] { 1.0 }, d, o, b));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Solve(o, d, new[] { 1.0, 1.0, 1.0 }, b));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Solve(o, d, o, new[] { 1.0, 1.0 }));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Solve(o, new[] { 2.0, double.NaN, 2.0 }, o, b));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Solve(new[] { 1.0, double.PositiveInfinity }, d, o, b));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Solve(o, d, o, new[] { 1.0, double.NaN, 1.0 }));
            // A solvable 1x1 system is accepted, a zero pivot is an InvalidOperationException.
            Assert.Equal(new[] { 2.0 }, Tridiagonal.Solve(Array.Empty<double>(), new[] { 4.0 }, Array.Empty<double>(), new[] { 8.0 }));
            Assert.Throws<InvalidOperationException>(() => Tridiagonal.Solve(Array.Empty<double>(), new[] { 0.0 }, Array.Empty<double>(), new[] { 1.0 }));
            Assert.Throws<InvalidOperationException>(() => Tridiagonal.Solve(new[] { 1.0 }, new[] { 1.0, 1.0 }, new[] { 1.0 }, new[] { 1.0, 1.0 }));
        }

        [Fact]
        public void HostMultiplyValidatesArguments()
        {
            var d = new[] { 2.0, 2.0, 2.0 };
            var o = new[] { 1.0, 1.0 };
            var x = new[] { 1.0, 1.0, 1.0 };
            Assert.Throws<ArgumentNullException>(() => Tridiagonal.Multiply(o, d, o, null!));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Multiply(o, d, o, new[] { 1.0 }));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Multiply(new[] { 1.0 }, d, o, x));
            Assert.Throws<ArgumentException>(() => Tridiagonal.Multiply(o, Array.Empty<double>(), o, x));
        }

        [Fact]
        public void HostSolveDoesNotModifyItsInputs()
        {
            RandomDominant(10, 51, out var lower, out var diagonal, out var upper, out var rhs);
            var (l, d, u, b) = ((double[])lower.Clone(), (double[])diagonal.Clone(), (double[])upper.Clone(), (double[])rhs.Clone());
            Tridiagonal.Solve(lower, diagonal, upper, rhs);
            Assert.Equal(l, lower);
            Assert.Equal(d, diagonal);
            Assert.Equal(u, upper);
            Assert.Equal(b, rhs);
        }

        private static double[] Filled(int n, double value)
        {
            var a = new double[n];
            Array.Fill(a, value);
            return a;
        }
    }
}
