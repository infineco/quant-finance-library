using System;
using InFine.QuantFinance.Numerics;

namespace InFine.QuantFinance.LongstaffSchwartz
{
    /// <summary>Conditioning treatment of the regression variables of <see cref="MultiFactorRegressor"/>.</summary>
    public enum RegressionScaling
    {
        /// <summary>Raw variables. Fine when they are of order one (the quadratic regressor of the GPU path works on raw spots).</summary>
        None,

        /// <summary>
        /// Each state variable (and the payoff function, if used) is centred and divided by its standard deviation over the
        /// regression sample before the basis is formed. A total-degree polynomial space is invariant under such an affine change
        /// of variables, so the fitted function is the same as with raw variables up to rounding; only the conditioning of the
        /// least-squares problem improves (spots of 100 and their fourth powers would otherwise span 1e8 in the design matrix).
        /// </summary>
        Standardize,
    }

    /// <summary>
    /// Least-squares fit of a continuation value on a <see cref="PolynomialBasis"/> in several state variables (Longstaff-Schwartz
    /// regression step for multi-asset and multi-factor products).
    /// <para>
    /// The design matrix (one row per regression path, one column per basis function) is factorised by Householder QR
    /// (<see cref="QrDecomposition"/>), never by the normal equations, which square the condition number; together with
    /// <see cref="RegressionScaling.Standardize"/> this stays accurate for degree 3 in several assets where the 3 x 3 Cramer
    /// solve of <see cref="QuadraticUnivariateRegressorStruct"/> would not. The fit is rejected (<see cref="TryFit"/> returns
    /// false) when there are fewer paths than basis functions or the design matrix is numerically rank deficient.
    /// </para>
    /// <para>
    /// Host side only, CPU path: the GPU Longstaff-Schwartz of this assembly keeps <see cref="QuadraticUnivariateRegressorStruct"/>
    /// (single factor, a 3 x 3 system accumulated by a reduction). A multi-factor GPU version needs a reduction over the
    /// symmetric Gram matrix and right-hand side of a basis of fixed maximal size, and the normal equations it implies; it is not
    /// provided. An instance is not thread safe (it owns scratch buffers for <see cref="Evaluate"/>).
    /// </para>
    /// </summary>
    public sealed class MultiFactorRegressor
    {
        readonly PolynomialBasis _basis;
        readonly double[] _shift;      // Dimension (+1 with payoff) centres
        readonly double[] _scale;      // and scales
        readonly double[] _coefficients;
        readonly double[] _z;          // scratch: scaled state
        readonly double[] _phi;        // scratch: basis values

        MultiFactorRegressor(PolynomialBasis basis, double[] shift, double[] scale, double[] coefficients)
        {
            _basis = basis;
            _shift = shift;
            _scale = scale;
            _coefficients = coefficients;
            _z = new double[basis.Dimension];
            _phi = new double[basis.Count];
        }

        /// <summary>The basis.</summary>
        public PolynomialBasis Basis { get { return _basis; } }

        /// <summary>
        /// Coefficients, in the order of the basis, of the polynomial in the variables as scaled by <see cref="Shift"/> and
        /// <see cref="Scale"/> (identical to the coefficients in the raw variables when the scaling is
        /// <see cref="RegressionScaling.None"/>). Copy.
        /// </summary>
        public double[] Coefficients { get { return (double[])_coefficients.Clone(); } }

        /// <summary>Centre subtracted from each variable (and, last, from the payoff when it is a basis function); 0 without scaling. Copy.</summary>
        public double[] Shift { get { return (double[])_shift.Clone(); } }

        /// <summary>Divisor of each variable (and of the payoff); 1 without scaling. Copy.</summary>
        public double[] Scale { get { return (double[])_scale.Clone(); } }

        /// <summary>
        /// Fits <c>y ~ sum_k c_k phi_k(x)</c> by least squares.
        /// </summary>
        /// <param name="basis">Basis, whose dimension is the number of state variables.</param>
        /// <param name="scaling">Conditioning of the variables.</param>
        /// <param name="count">Number of regression points n.</param>
        /// <param name="states">Row-major n x d state variables (read from index 0).</param>
        /// <param name="payoffs">n exercise values, used when the basis includes the payoff (may be null otherwise).</param>
        /// <param name="targets">n values to regress.</param>
        /// <param name="regressor">The fit, or null when it failed.</param>
        /// <returns>False when <paramref name="count"/> is smaller than the number of basis functions or the design matrix is numerically rank deficient.</returns>
        public static bool TryFit(PolynomialBasis basis, RegressionScaling scaling, int count, double[] states, double[] payoffs,
            double[] targets, out MultiFactorRegressor regressor)
        {
            if (basis == null) throw new ArgumentNullException(nameof(basis));
            if (states == null) throw new ArgumentNullException(nameof(states));
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (basis.IncludesPayoff && payoffs == null) throw new ArgumentNullException(nameof(payoffs));
            if (count < 0 || states.Length < count * basis.Dimension || targets.Length < count || (payoffs != null && payoffs.Length < count))
                throw new ArgumentException("The sample arrays are shorter than count.");
            regressor = null;
            int d = basis.Dimension;
            int m = basis.Count;
            if (count < m) return false;

            int vars = d + (basis.IncludesPayoff ? 1 : 0);
            var shift = new double[vars];
            var scale = new double[vars];
            for (int i = 0; i < vars; ++i) scale[i] = 1.0;
            if (scaling == RegressionScaling.Standardize)
            {
                for (int i = 0; i < vars; ++i)
                {
                    double mean = 0.0;
                    for (int s = 0; s < count; ++s) mean += Variable(i, d, s, states, payoffs);
                    mean /= count;
                    double ss = 0.0;
                    for (int s = 0; s < count; ++s)
                    {
                        double c = Variable(i, d, s, states, payoffs) - mean;
                        ss += c * c;
                    }
                    double sd = Math.Sqrt(ss / count);
                    shift[i] = mean;
                    scale[i] = sd > 0.0 ? sd : 1.0;
                }
            }

            var design = new double[count, m];
            var z = new double[d];
            var phi = new double[m];
            for (int s = 0; s < count; ++s)
            {
                for (int i = 0; i < d; ++i) z[i] = (states[s * d + i] - shift[i]) / scale[i];
                double pay = basis.IncludesPayoff ? (payoffs[s] - shift[d]) / scale[d] : 0.0;
                basis.Evaluate(z, 0, pay, phi);
                for (int k = 0; k < m; ++k) design[s, k] = phi[k];
            }

            var qr = new QrDecomposition(design);
            if (!qr.IsFullRank) return false;
            double[] y = targets;
            if (targets.Length != count)
            {
                y = new double[count];
                Array.Copy(targets, y, count);
            }
            regressor = new MultiFactorRegressor(basis, shift, scale, qr.Solve(y));
            return true;
        }

        /// <summary>Same as <see cref="TryFit"/> but throws <see cref="InvalidOperationException"/> when the fit fails.</summary>
        public static MultiFactorRegressor Fit(PolynomialBasis basis, RegressionScaling scaling, int count, double[] states, double[] payoffs, double[] targets)
        {
            if (!TryFit(basis, scaling, count, states, payoffs, targets, out MultiFactorRegressor regressor))
                throw new InvalidOperationException("The regression has fewer points than basis functions or a rank-deficient design matrix.");
            return regressor;
        }

        static double Variable(int i, int d, int sample, double[] states, double[] payoffs)
        {
            return i < d ? states[sample * d + i] : payoffs[sample];
        }

        /// <summary>Fitted continuation value at one point.</summary>
        /// <param name="state">The d state variables, read from <paramref name="offset"/> (raw, the scaling is applied here).</param>
        /// <param name="offset">Index of the first variable.</param>
        /// <param name="payoff">Exercise value (used only when the basis includes it).</param>
        public double Evaluate(double[] state, int offset, double payoff)
        {
            int d = _basis.Dimension;
            for (int i = 0; i < d; ++i) _z[i] = (state[offset + i] - _shift[i]) / _scale[i];
            double pay = _basis.IncludesPayoff ? (payoff - _shift[d]) / _scale[d] : 0.0;
            _basis.Evaluate(_z, 0, pay, _phi);
            double v = 0.0;
            for (int k = 0; k < _phi.Length; ++k) v += _coefficients[k] * _phi[k];
            return v;
        }
    }
}
