using System;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>Fixed elasticity beta, initial volatility alpha, correlation rho and volatility of volatility nu.</summary>
    public readonly record struct SabrParameters(double Alpha, double Beta, double Rho, double Nu)
    {
        internal bool Valid => Alpha > 0 && double.IsFinite(Alpha) && Beta >= 0 && Beta <= 1
            && Math.Abs(Rho) < 1 && Nu >= 0 && double.IsFinite(Nu);

        /// <summary>
        /// Hagan implied volatility for expiry in years. Normal requires beta zero. Black requires positive
        /// forward and strike after displacement. The shift is zero except for shifted lognormal.
        /// </summary>
        public VolatilityQuote Quote(double forward, double strike, double expiry, VolatilityQuoteType type,
            double shift = 0)
        {
            if (!Valid) throw new ArgumentOutOfRangeException(nameof(SabrParameters));
            if (!(expiry > 0 && double.IsFinite(expiry))) throw new ArgumentOutOfRangeException(nameof(expiry));
            if (!Geometry(forward, strike, type, shift, out double distance, out double scale, out double shape))
                throw new ArgumentException("Invalid SABR quote convention, shift, forward or strike.");

            double beta = type == VolatilityQuoteType.Normal ? -1 : Beta;
            double vol = SabrKernels.Volatility(distance, scale, shape, expiry, beta, Alpha, Rho, Nu);
            if (!(vol > 0 && double.IsFinite(vol))) throw new ArithmeticException("Invalid SABR approximation.");
            return type switch
            {
                VolatilityQuoteType.Normal => VolatilityQuote.Normal(vol),
                VolatilityQuoteType.ShiftedLognormal => VolatilityQuote.ShiftedLognormal(vol, shift),
                _ => VolatilityQuote.Lognormal(vol)
            };
        }

        // Strike terms are independent of all three fitted parameters.
        internal bool Geometry(double forward, double strike, VolatilityQuoteType type, double shift,
            out double distance, out double scale, out double shape)
        {
            distance = forward - strike;
            scale = shape = 1;
            if (type == VolatilityQuoteType.Normal)
                return Beta == 0 && shift == 0 && double.IsFinite(distance);
            if (type != VolatilityQuoteType.ShiftedLognormal && (type != VolatilityQuoteType.Lognormal || shift != 0))
                return false;

            double f = forward + shift, k = strike + shift;
            if (!(f > 0 && k > 0 && double.IsFinite(f) && double.IsFinite(k))) return false;
            double log = Math.Log(f / k);
            scale = Math.Exp(0.5 * (1 - Beta) * (Math.Log(f) + Math.Log(k)));
            distance = scale * log;
            double w = (1 - Beta) * log;
            shape = 1 + w * w * (1.0 / 24 + w * w / 1920);
            return scale > 0 && double.IsFinite(distance) && double.IsFinite(shape);
        }
    }

    /// <summary>One expiry/tenor slice. Strike and quote arrays correspond by index. Beta stays fixed.</summary>
    public sealed record SabrSmile(double Forward, double Expiry, double[] Strikes, VolatilityQuote[] Quotes,
        SabrParameters Initial);

    /// <summary>Outcome of one slice. Only Converged meets the absolute RMS volatility budget.</summary>
    public enum SabrStatus
    {
        Pending,
        Converged,
        InvalidInput,
        Underdetermined,
        IterationLimit,
        Stalled,
        NumericalFailure
    }

    /// <summary>
    /// Best fit and model minus market quote residuals in input order. Parameters are absent and residuals
    /// empty when no usable iterate exists. Iterations count attempted steps, including rejected trials.
    /// </summary>
    public sealed record SabrFit(SabrStatus Status, int Iterations, SabrParameters? Parameters,
        double Rms, double[] Residuals);
}
