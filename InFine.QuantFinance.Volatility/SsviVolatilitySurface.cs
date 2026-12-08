using System;
using System.Collections.Generic;
using InFine.QuantFinance.Numerics;

namespace InFine.QuantFinance.Volatility
{
    /// <summary>
    /// SSVI surface: <see cref="SsviParameters"/> plus the ATM total-variance curve <c>theta_t</c>, given at pillar
    /// expiries and interpolated in <c>theta</c> (linearly by default, see <see cref="SsviThetaInterpolation"/>).
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Between pillars <c>theta_t</c> is linear in <c>t</c>; before the first pillar
    /// <c>theta_t = theta_1 t / T_1</c> and after the last <c>theta_t = theta_n t / T_n</c> (flat ATM implied
    /// volatility), with <c>theta_0 = 0</c>. Non-decreasing pillars therefore give a non-decreasing <c>theta_t</c>,
    /// which with the power law makes the surface free of calendar arbitrage (Theorem 4.1).</item>
    /// <item>With <see cref="SsviThetaInterpolation.MonotoneCubic"/> the curve is the monotone cubic Hermite through
    /// <c>(0, 0), (T_1, theta_1), ..., (T_n, theta_n)</c> (Bessel slopes, Hyman/Fritsch-Carlson filter, shared with
    /// <c>Market</c>) and, after <c>T_n</c>, the straight line of the end slope <c>theta'(T_n)</c>. It is continuously
    /// differentiable on the whole of <c>[0, infinity)</c>, so <see cref="TotalVarianceTimeDerivative"/> (and the
    /// Dupire local volatility built on it) has no jump at the pillars, and it is non-decreasing whenever the pillars
    /// are, which preserves calendar no-arbitrage. The ATM implied volatility is then no longer flat outside the
    /// pillars, and the end slope can be zero (a flat <c>theta</c> after <c>T_n</c> when the last pillar is not
    /// increasing the total variance).</item>
    /// <item>Interpolating in <c>theta</c> rather than in total variance at fixed <c>k</c> keeps every expiry an exact
    /// SSVI slice, so the sufficient butterfly conditions apply between pillars too.</item>
    /// </list>
    /// </remarks>
    public sealed class SsviVolatilitySurface : VolatilitySurface
    {
        readonly double[] _maturities, _thetas;
        readonly double[]? _nodeTimes, _nodeThetas, _nodeSlopes; // monotone cubic only: origin plus pillars

        /// <summary>Creates the surface with linear <c>theta_t</c>.</summary>
        /// <param name="forwards">forward curve defining the moneyness.</param>
        /// <param name="parameters">SSVI parameters shared by every expiry.</param>
        /// <param name="maturities">pillar expiries, positive and strictly increasing.</param>
        /// <param name="atTheMoneyTotalVariances">ATM total variance <c>theta</c> at each pillar, positive. A decreasing
        /// pair is accepted (it is market data) but reported by <see cref="IsAtTheMoneyVarianceNonDecreasing"/>.</param>
        public SsviVolatilitySurface(IForwardCurve forwards, SsviParameters parameters, IReadOnlyList<double> maturities,
            IReadOnlyList<double> atTheMoneyTotalVariances)
            : this(forwards, parameters, maturities, atTheMoneyTotalVariances, SsviThetaInterpolation.Linear)
        {
        }

        /// <summary>Creates the surface with the chosen interpolation of <c>theta_t</c>.</summary>
        /// <param name="forwards">forward curve defining the moneyness.</param>
        /// <param name="parameters">SSVI parameters shared by every expiry.</param>
        /// <param name="maturities">pillar expiries, positive and strictly increasing.</param>
        /// <param name="atTheMoneyTotalVariances">ATM total variance <c>theta</c> at each pillar, positive.</param>
        /// <param name="interpolation">how <c>theta_t</c> is interpolated between the pillars.</param>
        public SsviVolatilitySurface(IForwardCurve forwards, SsviParameters parameters, IReadOnlyList<double> maturities,
            IReadOnlyList<double> atTheMoneyTotalVariances, SsviThetaInterpolation interpolation)
            : base(forwards)
        {
            if (interpolation != SsviThetaInterpolation.Linear && interpolation != SsviThetaInterpolation.MonotoneCubic)
                throw new ArgumentOutOfRangeException(nameof(interpolation), interpolation, "Unknown interpolation.");
            ArgumentNullException.ThrowIfNull(maturities);
            ArgumentNullException.ThrowIfNull(atTheMoneyTotalVariances);
            if (!(parameters.Eta > 0.0)) throw new ArgumentException("The SSVI parameters are uninitialised.", nameof(parameters));
            int n = maturities.Count;
            if (n == 0) throw new ArgumentException("At least one pillar is needed.", nameof(maturities));
            if (atTheMoneyTotalVariances.Count != n)
                throw new ArgumentException("There must be one ATM total variance per maturity.", nameof(atTheMoneyTotalVariances));
            _maturities = new double[n];
            _thetas = new double[n];
            for (int i = 0; i < n; i++)
            {
                double t = maturities[i], theta = atTheMoneyTotalVariances[i];
                if (!(t > 0.0) || double.IsInfinity(t) || (i > 0 && !(t > _maturities[i - 1])))
                    throw new ArgumentException("Maturities must be finite, positive and strictly increasing.", nameof(maturities));
                if (!(theta > 0.0) || double.IsInfinity(theta))
                    throw new ArgumentOutOfRangeException(nameof(atTheMoneyTotalVariances), theta, "ATM total variances must be finite and positive.");
                _maturities[i] = t;
                _thetas[i] = theta;
            }
            Parameters = parameters;
            Interpolation = interpolation;
            if (interpolation == SsviThetaInterpolation.MonotoneCubic)
            {
                _nodeTimes = new double[n + 1];
                _nodeThetas = new double[n + 1];
                _nodeSlopes = new double[n + 1];
                Array.Copy(_maturities, 0, _nodeTimes, 1, n);
                Array.Copy(_thetas, 0, _nodeThetas, 1, n);
                InterpolationKernels.MonotoneCubicSlopes(_nodeTimes, _nodeThetas, n + 1, _nodeSlopes);
            }
        }

        /// <summary>The SSVI parameters.</summary>
        public SsviParameters Parameters { get; }

        /// <summary>How <c>theta_t</c> is interpolated between the pillars.</summary>
        public SsviThetaInterpolation Interpolation { get; }

        /// <summary>Pillar expiries.</summary>
        public IReadOnlyList<double> Maturities => _maturities;

        /// <summary>ATM total variance at the pillars.</summary>
        public IReadOnlyList<double> AtTheMoneyTotalVariances => _thetas;

        /// <summary>True when the pillar ATM total variances never decrease (Theorem 4.1, condition 1).</summary>
        public bool IsAtTheMoneyVarianceNonDecreasing
        {
            get
            {
                for (int i = 1; i < _thetas.Length; i++) if (_thetas[i] < _thetas[i - 1]) return false;
                return true;
            }
        }

        /// <summary>
        /// The surface is free of static arbitrage by Gatheral-Jacquier's closed-form sufficient conditions:
        /// non-decreasing <c>theta_t</c> and the power-law condition of eq. (4.5).
        /// </summary>
        public bool SatisfiesSufficientNoArbitrageConditions =>
            IsAtTheMoneyVarianceNonDecreasing && Parameters.SatisfiesPowerLawNoArbitrageCondition;

        /// <summary>ATM total variance <c>theta_t</c> at any expiry (see the remarks for the interpolation).</summary>
        public double AtTheMoneyTotalVariance(double t)
        {
            RequireTime(t, allowZero: true);
            int n = _maturities.Length;
            if (_nodeTimes != null)
            {
                if (t >= _maturities[n - 1]) return _thetas[n - 1] + _nodeSlopes![n] * (t - _maturities[n - 1]);
                return InterpolationKernels.HermiteValue(_nodeTimes, _nodeThetas!, _nodeSlopes!, n + 1, t);
            }
            if (t <= _maturities[0]) return _thetas[0] * t / _maturities[0];
            if (t >= _maturities[n - 1]) return _thetas[n - 1] * t / _maturities[n - 1];
            int i = Array.BinarySearch(_maturities, t);
            if (i >= 0) return _thetas[i];
            int upper = ~i, lower = upper - 1;
            double lambda = (t - _maturities[lower]) / (_maturities[upper] - _maturities[lower]);
            return _thetas[lower] + lambda * (_thetas[upper] - _thetas[lower]);
        }

        /// <summary>
        /// <c>theta'(t)</c>, the slope of the ATM total-variance curve, for <c>t &gt;= 0</c>. With linear interpolation it
        /// is piecewise constant and jumps at every pillar, where this returns the right derivative (the slope of the
        /// segment starting there); before the first pillar it is <c>theta_1 / T_1</c> and from the last one on
        /// <c>theta_n / T_n</c>. With the monotone cubic it is continuous and this is its value (the end slope from the
        /// last pillar on).
        /// </summary>
        public double AtTheMoneyTotalVarianceDerivative(double t)
        {
            RequireTime(t, allowZero: true);
            int n = _maturities.Length;
            if (_nodeTimes != null)
            {
                if (t >= _maturities[n - 1]) return _nodeSlopes![n];
                return InterpolationKernels.HermiteDerivative(_nodeTimes, _nodeThetas!, _nodeSlopes!, n + 1, t);
            }
            if (t < _maturities[0]) return _thetas[0] / _maturities[0];
            if (t >= _maturities[n - 1]) return _thetas[n - 1] / _maturities[n - 1];
            int i = Array.BinarySearch(_maturities, t);
            int lower = i >= 0 ? i : ~i - 1;
            return (_thetas[lower + 1] - _thetas[lower]) / (_maturities[lower + 1] - _maturities[lower]);
        }

        /// <summary>
        /// Analytic <c>dw/dt</c> at fixed log-forward moneyness <paramref name="k"/>, for <paramref name="t"/> positive:
        /// <c>theta'(t) dw/d theta</c> (see <see cref="SsviParameters.TotalVarianceThetaDerivative"/>, which includes the
        /// dependence of <c>phi(theta)</c> on <c>theta</c>). It is discontinuous at the pillars with linear
        /// interpolation (right derivative at a pillar, see <see cref="AtTheMoneyTotalVarianceDerivative"/>).
        /// </summary>
        public override double TotalVarianceTimeDerivative(double t, double k)
        {
            RequireTime(t, allowZero: false);
            return AtTheMoneyTotalVarianceDerivative(t) * Parameters.TotalVarianceThetaDerivative(k, AtTheMoneyTotalVariance(t));
        }

        /// <inheritdoc />
        public override ITotalVarianceSlice Slice(double t)
        {
            double theta = AtTheMoneyTotalVariance(t);
            return theta > 0.0 ? Parameters.Slice(theta) : new SsviSlice(Parameters.Rho, 0.0, 0.0);
        }
    }

    /// <summary>Interpolation of the ATM total variance <c>theta_t</c> between the pillars of an <see cref="SsviVolatilitySurface"/>.</summary>
    public enum SsviThetaInterpolation
    {
        /// <summary>Linear in <c>t</c> (the default): flat ATM implied volatility outside the pillars, continuous
        /// <c>theta</c> but a slope that jumps at every pillar.</summary>
        Linear = 0,

        /// <summary>Monotone cubic Hermite (Fritsch-Carlson/Hyman) through the origin and the pillars, then a line of the end
        /// slope: continuously differentiable and non-decreasing on non-decreasing pillars.</summary>
        MonotoneCubic = 1,
    }
}
