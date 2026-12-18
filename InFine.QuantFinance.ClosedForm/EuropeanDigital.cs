using System;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>
    /// European digital prices under Black-Scholes-Merton with continuous dividends.
    /// A call pays above the strike and a put below it. An exact tie pays half on each side,
    /// both at expiry and when the terminal spot is deterministic.
    /// </summary>
    /// <remarks>
    /// Use the same inputs as <see cref="BlackScholes.Price"/>. Maturity is in years, rate and
    /// dividend yield are continuously compounded, and volatility is annualised. All numbers must
    /// be finite. Only the rate and dividend yield may be negative.
    /// </remarks>
    public static class EuropeanDigital
    {
        /// <summary>Present value of a cash payout at expiry if the option finishes in the money.</summary>
        /// <param name="payout">Non-negative cash amount, before discounting.</param>
        /// <exception cref="ArgumentOutOfRangeException">Invalid option type or numeric input.</exception>
        public static double CashOrNothing(OptionType type, double spot, double strike, double maturity,
            double rate, double dividendYield, double volatility, double payout)
        {
            BlackScholes.Validate(type, spot, nameof(spot), strike, maturity, rate, dividendYield, volatility);
            BlackScholes.RequireNonNegative(payout, nameof(payout));
            return EuropeanDigitalKernels.CashOrNothing((int)type, spot, strike, maturity, rate, dividendYield, volatility, payout);
        }

        /// <summary>Present value of one unit of the asset delivered at expiry if the option finishes in the money.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Invalid option type or numeric input.</exception>
        public static double AssetOrNothing(OptionType type, double spot, double strike, double maturity,
            double rate, double dividendYield, double volatility)
        {
            BlackScholes.Validate(type, spot, nameof(spot), strike, maturity, rate, dividendYield, volatility);
            return EuropeanDigitalKernels.AssetOrNothing((int)type, spot, strike, maturity, rate, dividendYield, volatility);
        }
    }
}
