using System;

namespace InFine.QuantFinance.Numerics
{
    /// <summary>
    /// Allocation-free kernels for a function tabulated on a uniform abscissa grid, stored as one row of a flat array.
    /// Like <see cref="InterpolationKernels"/> they follow the kernel rules (no allocation, no exception, no LINQ) and
    /// reference nothing, so they run on the host and, called from a <c>[Kernel]</c> method, on a device.
    /// </summary>
    public static class UniformGridKernels
    {
        /// <summary>
        /// Linear interpolation, flat outside the grid, of the <paramref name="count"/> values
        /// <c>values[offset .. offset + count - 1]</c> tabulated at <c>x_j = origin + j / inverseStep</c>.
        /// </summary>
        /// <remarks>
        /// The position <c>u = (x - origin) * inverseStep</c> is clamped to <c>[0, count - 1]</c>, which gives the flat
        /// extrapolation (the end value) with no search for the segment, only <see cref="System.Math.Min(double, double)"/>
        /// and <see cref="System.Math.Max(double, double)"/>, which vectorize. Exact at the nodes up to the rounding of
        /// <c>u</c>; between two nodes at distance <c>h</c> the error is at most <c>h^2 max|f''| / 8</c> for a twice
        /// differentiable <c>f</c>. Callers guarantee <c>count &gt;= 2</c>, <c>inverseStep &gt; 0</c>, a finite
        /// <paramref name="x"/> (a NaN would give an undefined index) and that the row lies inside <paramref name="values"/>.
        /// </remarks>
        /// <param name="values">flat storage of one or several rows.</param>
        /// <param name="offset">index of the first node of the row.</param>
        /// <param name="count">number of nodes of the row, at least 2.</param>
        /// <param name="origin">abscissa of the first node.</param>
        /// <param name="inverseStep">1 / (distance between two nodes), positive.</param>
        /// <param name="x">evaluation abscissa.</param>
        public static double LinearFlat(double[] values, int offset, int count, double origin, double inverseStep, double x)
        {
            double u = Math.Max(0.0, Math.Min((x - origin) * inverseStep, count - 1));
            int j = Math.Min((int)u, count - 2);
            double w = u - j;
            return (1.0 - w) * values[offset + j] + w * values[offset + j + 1];
        }
    }
}
