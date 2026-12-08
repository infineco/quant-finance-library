using System;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>
    /// Host-friendly API over <see cref="BachelierKernels"/>: European options on a forward under the Bachelier (normal)
    /// model <c>dF = sigma dW</c>. The forward and the strike may be zero or negative. Arguments are validated
    /// (exceptions); the kernels themselves never throw.
    /// </summary>
    public static class Bachelier
    {
        /// <summary>
        /// Bachelier price: discountFactor * undiscounted Bachelier price.
        /// </summary>
        /// <param name="type">call or put.</param>
        /// <param name="forward">forward for the expiry (finite, any sign).</param>
        /// <param name="strike">strike (finite, any sign).</param>
        /// <param name="discountFactor">discount factor to the payment date, non-negative.</param>
        /// <param name="maturity">time to expiry in years, non-negative.</param>
        /// <param name="volatility">normal volatility of the forward (forward units per square-root year), non-negative.</param>
        public static double Price(OptionType type, double forward, double strike, double discountFactor,
            double maturity, double volatility)
        {
            Validate(type, forward, strike, maturity, 0.0, volatility);
            BlackScholes.RequireNonNegative(discountFactor, nameof(discountFactor));
            return BachelierKernels.Price((int)type, forward, strike, discountFactor, maturity, volatility);
        }

        /// <summary>
        /// Undiscounted Bachelier price from the total standard deviation v = sigma sqrt(T).
        /// </summary>
        public static double NormalisedPrice(OptionType type, double forward, double strike, double stdDev)
        {
            Validate(type, forward, strike, 0.0, 0.0, stdDev);
            return BachelierKernels.NormalisedPrice((int)type, forward, strike, stdDev);
        }

        /// <summary>
        /// Bachelier price and Greeks with discount factor exp(-rate * maturity). Delta and gamma are derivatives with
        /// respect to the forward, vega with respect to the normal volatility, theta and rho hold the forward fixed,
        /// dividend rho is 0 (see <see cref="OptionGreeks"/>).
        /// </summary>
        public static OptionGreeks Greeks(OptionType type, double forward, double strike, double rate,
            double maturity, double volatility)
        {
            Validate(type, forward, strike, maturity, rate, volatility);
            BachelierKernels.Greeks((int)type, forward, strike, rate, maturity, volatility,
                out double price, out double delta, out double gamma, out double vega, out double theta,
                out double rho, out double vanna, out double volga, out double dualDelta);
            return new OptionGreeks(price, delta, gamma, vega, theta, rho, 0.0, vanna, volga, dualDelta);
        }

        internal static void Validate(OptionType type, double forward, double strike, double maturity, double rate,
            double volatility)
        {
            if (type != OptionType.Call && type != OptionType.Put)
                throw new ArgumentOutOfRangeException(nameof(type), type, "Option type must be Call or Put.");
            BlackScholes.RequireFinite(forward, nameof(forward));
            BlackScholes.RequireFinite(strike, nameof(strike));
            BlackScholes.RequireNonNegative(maturity, nameof(maturity));
            BlackScholes.RequireNonNegative(volatility, nameof(volatility));
            BlackScholes.RequireFinite(rate, nameof(rate));
        }
    }

    /// <summary>
    /// Host-friendly API for shifted (displaced) Black-76, see <see cref="ShiftedBlack76Kernels"/>: the forward
    /// <c>F + shift</c> is lognormal. Both <c>F + shift</c> and <c>K + shift</c> must be positive.
    /// </summary>
    public static class ShiftedBlack76
    {
        /// <summary>
        /// Shifted Black-76 price: discountFactor * undiscounted Black price of the shifted forward and strike.
        /// </summary>
        /// <param name="type">call or put.</param>
        /// <param name="forward">forward for the expiry; <c>forward + shift</c> must be positive.</param>
        /// <param name="strike">strike; <c>strike + shift</c> must be positive.</param>
        /// <param name="discountFactor">discount factor to the payment date, non-negative.</param>
        /// <param name="maturity">time to expiry in years, non-negative.</param>
        /// <param name="volatility">shifted lognormal volatility, non-negative.</param>
        /// <param name="shift">displacement added to the forward and the strike (finite).</param>
        public static double Price(OptionType type, double forward, double strike, double discountFactor,
            double maturity, double volatility, double shift)
        {
            Validate(type, forward, strike, maturity, 0.0, volatility, shift);
            BlackScholes.RequireNonNegative(discountFactor, nameof(discountFactor));
            return ShiftedBlack76Kernels.Price((int)type, forward, strike, discountFactor, maturity, volatility, shift);
        }

        /// <summary>
        /// Shifted Black-76 price and Greeks with discount factor exp(-rate * maturity): the Black-76 Greeks of the
        /// shifted forward and strike. Delta, gamma and vanna are derivatives with respect to the forward, dual delta
        /// with respect to the strike, vega with respect to the shifted lognormal volatility.
        /// </summary>
        public static OptionGreeks Greeks(OptionType type, double forward, double strike, double rate,
            double maturity, double volatility, double shift)
        {
            Validate(type, forward, strike, maturity, rate, volatility, shift);
            Black76Kernels.Greeks((int)type, forward + shift, strike + shift, rate, maturity, volatility,
                out double price, out double delta, out double gamma, out double vega, out double theta,
                out double rho, out double vanna, out double volga, out double dualDelta);
            return new OptionGreeks(price, delta, gamma, vega, theta, rho, 0.0, vanna, volga, dualDelta);
        }

        internal static void Validate(OptionType type, double forward, double strike, double maturity, double rate,
            double volatility, double shift)
        {
            if (type != OptionType.Call && type != OptionType.Put)
                throw new ArgumentOutOfRangeException(nameof(type), type, "Option type must be Call or Put.");
            BlackScholes.RequireFinite(forward, nameof(forward));
            BlackScholes.RequireFinite(strike, nameof(strike));
            BlackScholes.RequireFinite(shift, nameof(shift));
            RequireShiftedPositive(forward, shift, nameof(forward));
            RequireShiftedPositive(strike, shift, nameof(strike));
            BlackScholes.RequireNonNegative(maturity, nameof(maturity));
            BlackScholes.RequireNonNegative(volatility, nameof(volatility));
            BlackScholes.RequireFinite(rate, nameof(rate));
        }

        internal static void RequireShiftedPositive(double value, double shift, string name)
        {
            if (!(value + shift > 0.0))
                throw new ArgumentOutOfRangeException(name, value, name + " + shift must be positive (shift = " + shift + ").");
        }
    }
}
