using System;

namespace InFine.QuantFinance.Numerics
{
    /// <summary>
    /// Host-side tridiagonal linear algebra: validated, allocating wrappers around <see cref="TridiagonalKernels"/>. Not for
    /// kernels (it throws and allocates); use <see cref="TridiagonalKernels"/> there, or to reuse buffers.
    /// <para>
    /// Here a matrix of <c>n</c> rows is given by its <c>n</c> diagonal entries and its two off-diagonals of
    /// <c>n - 1</c> entries each: <c>lower[i]</c> is the entry <c>(i + 1, i)</c> and <c>upper[i]</c> the entry
    /// <c>(i, i + 1)</c>. (The kernels use arrays of <c>n</c> entries per system instead, so that the systems of a batch
    /// have a fixed slot.)
    /// </para>
    /// </summary>
    public static class Tridiagonal
    {
        /// <summary>
        /// Solves <c>A x = rhs</c> by the Thomas algorithm, which is Gaussian elimination without pivoting: it is stable
        /// when <c>A</c> is strictly diagonally dominant by rows (<c>|d_i| &gt; |l_{i-1}| + |u_i|</c>), or weakly dominant and
        /// irreducible, or symmetric positive definite, and may lose accuracy or fail otherwise.
        /// </summary>
        /// <param name="lower">Sub-diagonal, <c>n - 1</c> finite entries.</param>
        /// <param name="diagonal">Diagonal, <c>n &gt;= 1</c> finite entries.</param>
        /// <param name="upper">Super-diagonal, <c>n - 1</c> finite entries.</param>
        /// <param name="rhs">Right-hand side, <c>n</c> finite entries.</param>
        /// <returns>The solution <c>x</c>, a new array of <c>n</c> entries.</returns>
        /// <exception cref="ArgumentNullException">An array is <c>null</c>.</exception>
        /// <exception cref="ArgumentException">The lengths are inconsistent, <c>n</c> is zero, or an entry is not finite.</exception>
        /// <exception cref="InvalidOperationException">A pivot is zero (the matrix is singular or not suited to elimination
        /// without pivoting).</exception>
        public static double[] Solve(double[] lower, double[] diagonal, double[] upper, double[] rhs)
        {
            int n = Validate(lower, diagonal, upper, nameof(lower), nameof(diagonal), nameof(upper));
            if (rhs == null) throw new ArgumentNullException(nameof(rhs));
            if (rhs.Length != n) throw new ArgumentException($"Right-hand side has {rhs.Length} entries, expected {n}.", nameof(rhs));
            RequireFinite(rhs, nameof(rhs));

            var l = new double[n];
            var u = new double[n];
            Array.Copy(lower, 0, l, 1, n - 1);
            Array.Copy(upper, 0, u, 0, n - 1);
            var x = new double[n];
            int status = TridiagonalKernels.Solve(l, diagonal, u, rhs, x, new double[n], n, 0, 1);
            if (status != 0)
                throw new InvalidOperationException($"Zero pivot at row {status - 1}: the matrix is singular or needs pivoting.");
            return x;
        }

        /// <summary>Product <c>A x</c> of a tridiagonal matrix with a vector.</summary>
        /// <param name="lower">Sub-diagonal, <c>n - 1</c> finite entries.</param>
        /// <param name="diagonal">Diagonal, <c>n &gt;= 1</c> finite entries.</param>
        /// <param name="upper">Super-diagonal, <c>n - 1</c> finite entries.</param>
        /// <param name="x">The vector, <c>n</c> entries.</param>
        /// <returns>A new array of <c>n</c> entries.</returns>
        /// <exception cref="ArgumentNullException">An array is <c>null</c>.</exception>
        /// <exception cref="ArgumentException">The lengths are inconsistent, <c>n</c> is zero, or a matrix entry is not finite.</exception>
        public static double[] Multiply(double[] lower, double[] diagonal, double[] upper, double[] x)
        {
            int n = Validate(lower, diagonal, upper, nameof(lower), nameof(diagonal), nameof(upper));
            if (x == null) throw new ArgumentNullException(nameof(x));
            if (x.Length != n) throw new ArgumentException($"Vector has {x.Length} entries, expected {n}.", nameof(x));

            var l = new double[n];
            var u = new double[n];
            Array.Copy(lower, 0, l, 1, n - 1);
            Array.Copy(upper, 0, u, 0, n - 1);
            var result = new double[n];
            TridiagonalKernels.Multiply(l, diagonal, u, x, result, n, 0, 1);
            return result;
        }

        private static int Validate(double[] lower, double[] diagonal, double[] upper, string lowerName, string diagonalName, string upperName)
        {
            if (lower == null) throw new ArgumentNullException(lowerName);
            if (diagonal == null) throw new ArgumentNullException(diagonalName);
            if (upper == null) throw new ArgumentNullException(upperName);
            int n = diagonal.Length;
            if (n == 0) throw new ArgumentException("A tridiagonal matrix needs at least one row.", diagonalName);
            if (lower.Length != n - 1) throw new ArgumentException($"Sub-diagonal has {lower.Length} entries, expected {n - 1}.", lowerName);
            if (upper.Length != n - 1) throw new ArgumentException($"Super-diagonal has {upper.Length} entries, expected {n - 1}.", upperName);
            RequireFinite(lower, lowerName);
            RequireFinite(diagonal, diagonalName);
            RequireFinite(upper, upperName);
            return n;
        }

        private static void RequireFinite(double[] values, string name)
        {
            for (int i = 0; i < values.Length; i++)
                if (!double.IsFinite(values[i]))
                    throw new ArgumentException($"Entry {i} is not finite.", name);
        }
    }
}
