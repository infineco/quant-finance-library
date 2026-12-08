using System;

namespace InFine.QuantFinance.Volatility
{
    /// <summary>
    /// Dupire local volatility of an implied-volatility surface, in total-variance form (Gatheral, "The Volatility
    /// Surface", 2006, eq. 1.10):
    /// <c>sigma_loc^2(t, k) = (dw/dt) / [1 - (k/w) w_k + (1/4)(-1/4 - 1/w + k^2/w^2) w_k^2 + (1/2) w_kk]</c>,
    /// with <c>w(t, k)</c> the total implied variance, <c>k = ln(S / F(t))</c> the log-forward moneyness and the
    /// derivatives in <c>k</c> taken at fixed <c>t</c>, <c>dw/dt</c> at fixed <c>k</c>.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>The inputs are <see cref="ITotalVarianceSlice"/> (<c>w</c>, <c>w_k</c>, <c>w_kk</c>) and
    /// <see cref="VolatilitySurface.TotalVarianceTimeDerivative"/>: analytic for <see cref="SsviVolatilitySurface"/>
    /// and <see cref="SviVolatilitySurface"/>, a central finite difference for any other surface. With deterministic
    /// rates and dividends the formula holds in the forward moneyness for any forward curve, so it is the local
    /// volatility of the spot at level <c>S</c> and time <c>t</c>: <see cref="LocalVolatility"/> maps <c>S</c> to
    /// <c>k = ln(S / F(t))</c> with the surface's <see cref="VolatilitySurface.Forwards"/>.</item>
    /// <item>The denominator is exactly the butterfly function <c>g(k)</c> of
    /// <see cref="ArbitrageChecks.ButterflyDensity{TSlice}"/> (it is proportional to the implied density), and the
    /// numerator is positive iff total variance increases in <c>t</c> at fixed <c>k</c> (no calendar arbitrage). On an
    /// arbitrage-free surface both are positive and the formula is returned as is.</item>
    /// <item>Elsewhere the result is floored, never NaN, and says so: a denominator below
    /// <see cref="DenominatorFloor"/> is replaced by it, a negative <c>dw/dt</c> counts as zero, and the local variance
    /// is clamped to [<see cref="MinimumLocalVariance"/>, <see cref="MaximumLocalVariance"/>]. <see cref="Evaluate"/>
    /// and <see cref="TryLocalVariance"/> expose which of these happened (<see cref="LocalVarianceFlags"/>).</item>
    /// <item>The time must be positive: at <c>t = 0</c> the total variance vanishes and the formula is 0/0, so
    /// <see cref="Evaluate"/> throws. Near 0 the value is that of the surface's short-expiry behaviour (for SSVI with
    /// <c>phi(theta)</c> growing as <c>theta</c> falls, the wings can leave the regular region); a simulation grid
    /// should start at a small positive time rather than 0.</item>
    /// </list>
    /// </remarks>
    public sealed class LocalVolatilitySurface
    {
        /// <summary>Default <see cref="DenominatorFloor"/>: <c>1e-6</c>.</summary>
        public const double DefaultDenominatorFloor = 1e-6;

        /// <summary>Default <see cref="MinimumLocalVariance"/>: <c>1e-8</c> (a local volatility of 1e-4).</summary>
        public const double DefaultMinimumLocalVariance = 1e-8;

        /// <summary>Default <see cref="MaximumLocalVariance"/>: <c>100</c> (a local volatility of 10, i.e. 1000%).</summary>
        public const double DefaultMaximumLocalVariance = 100.0;

        /// <summary>Wraps <paramref name="surface"/>.</summary>
        /// <param name="surface">the implied-volatility surface.</param>
        /// <param name="denominatorFloor">smallest denominator <c>g</c> used, positive; below it the point is flagged.</param>
        /// <param name="minimumLocalVariance">lower clamp of the local variance, positive.</param>
        /// <param name="maximumLocalVariance">upper clamp of the local variance, above the lower one.</param>
        public LocalVolatilitySurface(VolatilitySurface surface, double denominatorFloor = DefaultDenominatorFloor,
            double minimumLocalVariance = DefaultMinimumLocalVariance, double maximumLocalVariance = DefaultMaximumLocalVariance)
        {
            ArgumentNullException.ThrowIfNull(surface);
            if (!(denominatorFloor > 0.0) || double.IsInfinity(denominatorFloor))
                throw new ArgumentOutOfRangeException(nameof(denominatorFloor), denominatorFloor, "The denominator floor must be finite and positive.");
            if (!(minimumLocalVariance > 0.0) || double.IsInfinity(minimumLocalVariance))
                throw new ArgumentOutOfRangeException(nameof(minimumLocalVariance), minimumLocalVariance, "The minimum local variance must be finite and positive.");
            if (!(maximumLocalVariance > minimumLocalVariance) || double.IsInfinity(maximumLocalVariance))
                throw new ArgumentOutOfRangeException(nameof(maximumLocalVariance), maximumLocalVariance, "The maximum local variance must be finite and above the minimum.");
            ImpliedSurface = surface;
            DenominatorFloor = denominatorFloor;
            MinimumLocalVariance = minimumLocalVariance;
            MaximumLocalVariance = maximumLocalVariance;
        }

        /// <summary>The implied-volatility surface.</summary>
        public VolatilitySurface ImpliedSurface { get; }

        /// <summary>Smallest denominator (butterfly function <c>g</c>) used in the formula.</summary>
        public double DenominatorFloor { get; }

        /// <summary>Lower clamp of the local variance.</summary>
        public double MinimumLocalVariance { get; }

        /// <summary>Upper clamp of the local variance.</summary>
        public double MaximumLocalVariance { get; }

        /// <summary>
        /// Local variance at expiry <paramref name="t"/> (positive) and log-forward moneyness <paramref name="k"/>,
        /// with the numerator, the denominator and the floors that were applied.
        /// </summary>
        public LocalVarianceEvaluation Evaluate(double t, double k)
        {
            if (!double.IsFinite(t) || !(t > 0.0))
                throw new ArgumentOutOfRangeException(nameof(t), t, "The local variance needs a finite, positive time.");
            if (!double.IsFinite(k)) throw new ArgumentOutOfRangeException(nameof(k), k, "The moneyness must be finite.");

            var slice = ImpliedSurface.Slice(t);
            double w = slice.TotalVariance(k);
            double denominator = ArbitrageChecks.ButterflyDensity(slice, k); // NaN unless w > 0
            double numerator = ImpliedSurface.TotalVarianceTimeDerivative(t, k);
            if (!(w > 0.0) || !double.IsFinite(denominator) || !double.IsFinite(numerator))
                return new LocalVarianceEvaluation(MinimumLocalVariance, numerator, denominator, LocalVarianceFlags.Undefined);

            var flags = LocalVarianceFlags.None;
            double effectiveNumerator = numerator;
            if (numerator < 0.0)
            {
                flags |= LocalVarianceFlags.NegativeTimeDerivative;
                effectiveNumerator = 0.0;
            }
            double effectiveDenominator = denominator;
            if (denominator < DenominatorFloor)
            {
                flags |= LocalVarianceFlags.DenominatorFloored;
                effectiveDenominator = DenominatorFloor;
            }
            double variance = effectiveNumerator / effectiveDenominator;
            if (variance < MinimumLocalVariance)
            {
                flags |= LocalVarianceFlags.BelowMinimum;
                variance = MinimumLocalVariance;
            }
            else if (variance > MaximumLocalVariance)
            {
                flags |= LocalVarianceFlags.AboveMaximum;
                variance = MaximumLocalVariance;
            }
            return new LocalVarianceEvaluation(variance, numerator, denominator, flags);
        }

        /// <summary>
        /// Same as <see cref="Evaluate"/> at the spot level <paramref name="level"/> (positive), with
        /// <c>k = ln(level / F(t))</c> from the surface's forward curve.
        /// </summary>
        public LocalVarianceEvaluation EvaluateAtLevel(double t, double level)
        {
            if (!double.IsFinite(t) || !(t > 0.0))
                throw new ArgumentOutOfRangeException(nameof(t), t, "The local variance needs a finite, positive time.");
            if (!(level > 0.0) || double.IsInfinity(level))
                throw new ArgumentOutOfRangeException(nameof(level), level, "The level must be finite and positive.");
            return Evaluate(t, Math.Log(level / ImpliedSurface.Forwards.Forward(t)));
        }

        /// <summary>Floored local variance at <paramref name="t"/> and <paramref name="k"/> (see <see cref="Evaluate"/> for the flags).</summary>
        public double LocalVariance(double t, double k) => Evaluate(t, k).LocalVariance;

        /// <summary>Floored local variance at <paramref name="t"/> and the spot level <paramref name="level"/>.</summary>
        public double LocalVarianceAtLevel(double t, double level) => EvaluateAtLevel(t, level).LocalVariance;

        /// <summary>Floored local volatility at <paramref name="t"/> and the spot level <paramref name="level"/>: the square root of <see cref="LocalVarianceAtLevel"/>.</summary>
        public double LocalVolatility(double t, double level) => Math.Sqrt(EvaluateAtLevel(t, level).LocalVariance);

        /// <summary>
        /// Local variance at <paramref name="t"/> and <paramref name="k"/> in <paramref name="localVariance"/> (always
        /// finite, floored when needed); returns true iff no floor was applied, i.e. the point is free of butterfly and
        /// calendar arbitrage and the value is the raw formula.
        /// </summary>
        public bool TryLocalVariance(double t, double k, out double localVariance)
        {
            var evaluation = Evaluate(t, k);
            localVariance = evaluation.LocalVariance;
            return evaluation.IsRegular;
        }
    }

    /// <summary>What <see cref="LocalVolatilitySurface"/> had to do to return a finite local variance.</summary>
    [Flags]
    public enum LocalVarianceFlags
    {
        /// <summary>The raw formula, no floor.</summary>
        None = 0,

        /// <summary>The denominator (butterfly function <c>g</c>) was below the floor: butterfly arbitrage or its edge.</summary>
        DenominatorFloored = 1,

        /// <summary><c>dw/dt &lt; 0</c> at fixed <c>k</c>: calendar arbitrage; the numerator was taken as zero.</summary>
        NegativeTimeDerivative = 2,

        /// <summary>The local variance was raised to the minimum.</summary>
        BelowMinimum = 4,

        /// <summary>The local variance was lowered to the maximum.</summary>
        AboveMaximum = 8,

        /// <summary>The total variance is not positive or a derivative is not finite; the minimum is returned.</summary>
        Undefined = 16,
    }

    /// <summary>One evaluation of <see cref="LocalVolatilitySurface"/>.</summary>
    public readonly struct LocalVarianceEvaluation
    {
        internal LocalVarianceEvaluation(double localVariance, double numerator, double denominator, LocalVarianceFlags flags)
        {
            LocalVariance = localVariance; Numerator = numerator; Denominator = denominator; Flags = flags;
        }

        /// <summary>The local variance returned: the raw formula when <see cref="IsRegular"/>, finite and floored otherwise.</summary>
        public double LocalVariance { get; }

        /// <summary>Unfloored <c>dw/dt</c> at fixed <c>k</c> (NaN if the surface could not provide it).</summary>
        public double Numerator { get; }

        /// <summary>Unfloored denominator, the butterfly function <c>g(k)</c> (NaN where the total variance is not positive).</summary>
        public double Denominator { get; }

        /// <summary>The floors that were applied.</summary>
        public LocalVarianceFlags Flags { get; }

        /// <summary>True when no floor was applied.</summary>
        public bool IsRegular => Flags == LocalVarianceFlags.None;
    }
}
