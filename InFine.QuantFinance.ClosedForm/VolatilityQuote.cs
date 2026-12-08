using System;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>The model a volatility quote is expressed in.</summary>
    public enum VolatilityQuoteType
    {
        /// <summary>Black (lognormal) volatility of the forward: <c>dF = sigma F dW</c>.</summary>
        Lognormal = 0,

        /// <summary>Shifted (displaced) lognormal volatility: <c>dF = sigma (F + shift) dW</c>.</summary>
        ShiftedLognormal = 1,

        /// <summary>Normal (Bachelier) volatility of the forward, in forward units: <c>dF = sigma dW</c>.</summary>
        Normal = 2,
    }

    /// <summary>
    /// A volatility level together with the model that gives it a meaning (lognormal, shifted lognormal or normal), so
    /// that an option price can be recovered from the quote. Used for the market prices of
    /// <see cref="HullWhiteCalibrationTarget"/>.
    /// </summary>
    public readonly struct VolatilityQuote
    {
        private VolatilityQuote(VolatilityQuoteType type, double volatility, double shift)
        {
            Type = type;
            Volatility = volatility;
            Shift = shift;
        }

        /// <summary>The model the volatility is quoted in.</summary>
        public VolatilityQuoteType Type { get; }

        /// <summary>The volatility level (non-negative).</summary>
        public double Volatility { get; }

        /// <summary>The displacement of a <see cref="VolatilityQuoteType.ShiftedLognormal"/> quote; 0 otherwise.</summary>
        public double Shift { get; }

        /// <summary>A Black (lognormal) volatility.</summary>
        public static VolatilityQuote Lognormal(double volatility)
        {
            BlackScholes.RequireNonNegative(volatility, nameof(volatility));
            return new VolatilityQuote(VolatilityQuoteType.Lognormal, volatility, 0.0);
        }

        /// <summary>A shifted Black volatility: the forward and the strike are displaced by <paramref name="shift"/>.</summary>
        public static VolatilityQuote ShiftedLognormal(double volatility, double shift)
        {
            BlackScholes.RequireNonNegative(volatility, nameof(volatility));
            BlackScholes.RequireFinite(shift, nameof(shift));
            return new VolatilityQuote(VolatilityQuoteType.ShiftedLognormal, volatility, shift);
        }

        /// <summary>A normal (Bachelier) volatility, in forward units per square-root year (0.01 is 100 basis points).</summary>
        public static VolatilityQuote Normal(double volatility)
        {
            BlackScholes.RequireNonNegative(volatility, nameof(volatility));
            return new VolatilityQuote(VolatilityQuoteType.Normal, volatility, 0.0);
        }

        /// <summary>
        /// Undiscounted price of a call (<paramref name="sign"/> = +1) or put (-1) on <paramref name="forward"/> with strike
        /// <paramref name="strike"/> expiring in <paramref name="expiry"/> years, under the quoted model.
        /// A shifted quote requires <c>forward + shift</c> and <c>strike + shift</c> to be positive.
        /// </summary>
        public double UndiscountedPrice(int sign, double forward, double strike, double expiry)
        {
            if (sign != 1 && sign != -1) throw new ArgumentOutOfRangeException(nameof(sign), sign, "sign must be +1 or -1.");
            double stdDev = Volatility * Math.Sqrt(expiry);
            switch (Type)
            {
                case VolatilityQuoteType.Normal:
                    return BachelierKernels.NormalisedPrice(sign, forward, strike, stdDev);
                case VolatilityQuoteType.ShiftedLognormal:
                    ShiftedBlack76.RequireShiftedPositive(forward, Shift, nameof(forward));
                    ShiftedBlack76.RequireShiftedPositive(strike, Shift, nameof(strike));
                    return Black76Kernels.NormalisedPrice(sign, forward + Shift, strike + Shift, stdDev);
                default:
                    return Black76Kernels.NormalisedPrice(sign, forward, strike, stdDev);
            }
        }
    }
}
