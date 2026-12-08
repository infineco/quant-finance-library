using System;

namespace InFine.QuantFinance.Numerics
{
    /// <summary>
    /// Allocation-free tridiagonal linear algebra on plain arrays, written under the kernel rules (no allocation, no
    /// exceptions, no LINQ): the Thomas algorithm and the product of a tridiagonal matrix with a vector. Finite-difference
    /// engines call these once per system on caller-owned buffers, on the host or inside a kernel.
    /// <para>
    /// <b>Layout.</b> A system of <c>n</c> unknowns is read from arrays holding, for row <c>i</c> in <c>[0, n-1]</c>, the
    /// entries at index <c>offset + i * stride</c>: <c>lower[i]</c> is the entry left of the diagonal (column <c>i-1</c>,
    /// unused for <c>i = 0</c>), <c>diagonal[i]</c> the diagonal and <c>upper[i]</c> the entry right of it (column
    /// <c>i+1</c>, unused for <c>i = n-1</c>). All arrays of a call share the same <c>offset</c> and <c>stride</c> and
    /// hold at least <c>offset + (n-1) * stride + 1</c> elements. A stride of 1 is one contiguous system. A batch of
    /// <c>B</c> systems can be stored either one after the other (system <c>s</c> at offset <c>s * n</c>, stride 1) or
    /// interleaved (system <c>s</c> at offset <c>s</c>, stride <c>B</c>), which gives coalesced memory access when thread
    /// <c>s</c> of a GPU kernel handles system <c>s</c>.
    /// </para>
    /// <para>
    /// <b>Stability.</b> The Thomas algorithm is Gaussian elimination without pivoting, so it is only guaranteed
    /// stable (and every pivot non-zero) when the matrix is strictly diagonally dominant by rows,
    /// <c>|d_i| &gt; |l_i| + |u_i|</c>, or weakly dominant and irreducible. It is also stable for symmetric positive definite
    /// matrices and for M-matrices. The implicit steps of finite-difference schemes (identity plus a positive multiple of
    /// a diffusion operator, with upwinding where the drift dominates) have this property. A matrix without it may
    /// produce a large error or hit a zero pivot, which <see cref="Solve"/> reports through its return value.
    /// </para>
    /// </summary>
    public static class TridiagonalKernels
    {
        /// <summary>
        /// Solves <c>A x = rhs</c> for the tridiagonal matrix <c>A</c> by the Thomas algorithm (forward elimination and back
        /// substitution), in O(n) time. <paramref name="lower"/>, <paramref name="diagonal"/>, <paramref name="upper"/> and
        /// <paramref name="rhs"/> are not modified. See <see cref="TridiagonalKernels"/> for the layout and the stability
        /// condition.
        /// </summary>
        /// <param name="lower">Sub-diagonal, entries <c>1..n-1</c> used.</param>
        /// <param name="diagonal">Diagonal, entries <c>0..n-1</c> used.</param>
        /// <param name="upper">Super-diagonal, entries <c>0..n-2</c> used.</param>
        /// <param name="rhs">Right-hand side. May be the same array as <paramref name="solution"/>.</param>
        /// <param name="solution">Receives <c>x</c>. Must not be <paramref name="lower"/>, <paramref name="diagonal"/>,
        /// <paramref name="upper"/> or <paramref name="scratch"/>.</param>
        /// <param name="scratch">Work array (the modified super-diagonal), <c>n</c> entries written; a distinct array.</param>
        /// <param name="n">Number of unknowns, at least 1.</param>
        /// <param name="offset">Index of row 0 in every array.</param>
        /// <param name="stride">Distance between consecutive rows in every array, at least 1.</param>
        /// <returns>
        /// 0 on success; otherwise the 1-based index of the first row whose pivot is zero or not a number, in which case
        /// <paramref name="solution"/> is undefined.
        /// </returns>
        public static int Solve(double[] lower, double[] diagonal, double[] upper, double[] rhs, double[] solution,
            double[] scratch, int n, int offset, int stride)
        {
            var pivot = diagonal[offset];
            if (!(Math.Abs(pivot) > 0.0)) return 1;
            scratch[offset] = upper[offset] / pivot;
            solution[offset] = rhs[offset] / pivot;
            var k = offset;
            for (var i = 1; i < n; i++)
            {
                var prev = k;
                k += stride;
                var l = lower[k];
                pivot = diagonal[k] - l * scratch[prev];
                if (!(Math.Abs(pivot) > 0.0)) return i + 1;
                scratch[k] = upper[k] / pivot;
                solution[k] = (rhs[k] - l * solution[prev]) / pivot;
            }
            for (var i = n - 2; i >= 0; i--)
            {
                var next = k;
                k -= stride;
                solution[k] -= scratch[k] * solution[next];
            }
            return 0;
        }

        /// <summary>
        /// Product <c>result = A x</c> of the tridiagonal matrix <c>A</c> with a vector, in O(n) time: the explicit half of
        /// a Crank-Nicolson step. See <see cref="TridiagonalKernels"/> for the layout; all five arrays share
        /// <paramref name="offset"/> and <paramref name="stride"/>.
        /// </summary>
        /// <param name="lower">Sub-diagonal, entries <c>1..n-1</c> used.</param>
        /// <param name="diagonal">Diagonal, entries <c>0..n-1</c> used.</param>
        /// <param name="upper">Super-diagonal, entries <c>0..n-2</c> used.</param>
        /// <param name="x">The vector.</param>
        /// <param name="result">Receives <c>A x</c>; must not be the same array as <paramref name="x"/>.</param>
        /// <param name="n">Number of rows, at least 1.</param>
        /// <param name="offset">Index of row 0 in every array.</param>
        /// <param name="stride">Distance between consecutive rows in every array, at least 1.</param>
        public static void Multiply(double[] lower, double[] diagonal, double[] upper, double[] x, double[] result,
            int n, int offset, int stride)
        {
            if (n == 1)
            {
                result[offset] = diagonal[offset] * x[offset];
                return;
            }
            var k = offset;
            result[k] = diagonal[k] * x[k] + upper[k] * x[k + stride];
            for (var i = 1; i < n - 1; i++)
            {
                k += stride;
                result[k] = lower[k] * x[k - stride] + diagonal[k] * x[k] + upper[k] * x[k + stride];
            }
            k += stride;
            result[k] = lower[k] * x[k - stride] + diagonal[k] * x[k];
        }
    }
}
