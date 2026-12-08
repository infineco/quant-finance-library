using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.LongstaffSchwartz
{
    /// <summary>
    /// Polynomial regression basis of the Longstaff-Schwartz continuation value in <c>d</c> state variables: all monomials
    /// <c>x_1^e_1 ... x_d^e_d</c> of total degree <c>e_1 + ... + e_d &lt;= p</c> (the constant first, then by increasing total
    /// degree, within a degree in graded lexicographic order of the exponents with the first variable varying slowest),
    /// optionally followed by the exercise value itself as one more basis function.
    /// <para>
    /// The number of functions is <c>C(d + p, p)</c> (+1 with the payoff): 3 for d = 1, p = 2 (the span of the quadratic regressor of
    /// <see cref="QuadraticUnivariateRegressorStruct"/>), 6 for d = 2, p = 2, 10 for d = 3, p = 2, 10 for d = 2, p = 3. It grows
    /// like <c>d^p</c>, so a high degree in many assets needs many paths: the in-the-money regression sample must be much larger than
    /// <see cref="Count"/>.
    /// </para>
    /// Host side only (validates with exceptions, allocates); it does not use any Hybridizer type.
    /// </summary>
    public sealed class PolynomialBasis
    {
        readonly int[] _exponents;   // monomials x Dimension exponents, row-major (the payoff function is not a row)
        readonly int _monomials;

        /// <summary>Creates the basis.</summary>
        /// <param name="dimension">Number of state variables d, at least 1.</param>
        /// <param name="degree">Maximal total degree p, at least 0.</param>
        /// <param name="includePayoff">Adds the immediate exercise value as the last basis function (see <see cref="Evaluate"/>).</param>
        public PolynomialBasis(int dimension, int degree, bool includePayoff = false)
        {
            if (dimension < 1) throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "At least one state variable is required.");
            if (degree < 0) throw new ArgumentOutOfRangeException(nameof(degree), degree, "The degree cannot be negative.");
            Dimension = dimension;
            Degree = degree;
            IncludesPayoff = includePayoff;

            var list = new List<int[]>();
            var e = new int[dimension];
            for (int total = 0; total <= degree; ++total)
                Enumerate(list, e, 0, total);
            _monomials = list.Count;
            _exponents = new int[_monomials * dimension];
            for (int k = 0; k < _monomials; ++k)
                Array.Copy(list[k], 0, _exponents, k * dimension, dimension);
            Count = _monomials + (includePayoff ? 1 : 0);
        }

        static void Enumerate(List<int[]> list, int[] e, int position, int remaining)
        {
            if (position == e.Length - 1)
            {
                e[position] = remaining;
                list.Add((int[])e.Clone());
                return;
            }
            for (int v = remaining; v >= 0; --v)
            {
                e[position] = v;
                Enumerate(list, e, position + 1, remaining - v);
            }
        }

        /// <summary>Number of state variables d.</summary>
        public int Dimension { get; }

        /// <summary>Maximal total degree p of the monomials.</summary>
        public int Degree { get; }

        /// <summary>True when the exercise value is the last basis function.</summary>
        public bool IncludesPayoff { get; }

        /// <summary>Number of basis functions, payoff included.</summary>
        public int Count { get; }

        /// <summary>Exponent of variable <paramref name="variable"/> in monomial <paramref name="monomial"/> (monomials only, not the payoff function).</summary>
        public int Exponent(int monomial, int variable)
        {
            if ((uint)monomial >= (uint)_monomials) throw new ArgumentOutOfRangeException(nameof(monomial));
            if ((uint)variable >= (uint)Dimension) throw new ArgumentOutOfRangeException(nameof(variable));
            return _exponents[monomial * Dimension + variable];
        }

        /// <summary>
        /// Evaluates the basis at one point.
        /// </summary>
        /// <param name="state">The d state variables, read from <paramref name="offset"/>.</param>
        /// <param name="offset">Index of the first variable in <paramref name="state"/>.</param>
        /// <param name="payoff">Exercise value, used (as is) by the last function when <see cref="IncludesPayoff"/>, ignored otherwise.</param>
        /// <param name="result"><see cref="Count"/> values are written from index 0.</param>
        public void Evaluate(double[] state, int offset, double payoff, double[] result)
        {
            for (int k = 0; k < _monomials; ++k)
            {
                double v = 1.0;
                int row = k * Dimension;
                for (int i = 0; i < Dimension; ++i)
                {
                    int p = _exponents[row + i];
                    double x = state[offset + i];
                    for (int q = 0; q < p; ++q) v *= x;
                }
                result[k] = v;
            }
            if (IncludesPayoff) result[_monomials] = payoff;
        }
    }
}
