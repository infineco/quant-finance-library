using System;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Volatility
{
    /// <summary>Domestic PV and derivatives per one unit of the input (not per percentage point).</summary>
    public readonly record struct EquityQuantoResult(double Price, double EquityDelta,
        double FxVolatilitySensitivity, double CorrelationSensitivity);

    /// <summary>
    /// European foreign-equity payoffs converted at a fixed domestic-per-foreign rate, under deterministic curves
    /// and constant lognormal equity/FX volatilities. See docs/equity-quanto.md for quotation and risk conventions.
    /// </summary>
    public sealed class EquityQuanto
    {
        public FxPair Pair { get; }
        public FxCurrency SettlementCurrency { get; }
        public IYieldCurve DomesticCurve { get; }
        public IYieldCurve ForeignCurve { get; }
        public double EquitySpot { get; }
        public double DividendYield { get; }
        public double EquityVolatility { get; }
        public double FxVolatility { get; }
        /// <summary>Correlation of equity log returns with log returns of the supplied quote-per-base FX pair.</summary>
        public double Correlation { get; }
        /// <summary>Fixed domestic currency units per foreign currency unit, independent of pair orientation.</summary>
        public double ConversionRate { get; }

        /// <summary>
        /// Domestic is the settlement currency; foreign is the equity currency (the other currency in pair).
        /// Curves share a reference date. Maturities are common model times in years from that date.
        /// The continuous dividend yield and volatilities are annual decimal values.
        /// </summary>
        public EquityQuanto(FxPair pair, FxCurrency settlementCurrency, IYieldCurve domesticCurve,
            IYieldCurve foreignCurve, double equitySpot, double dividendYield, double equityVolatility,
            double fxVolatility, double correlation, double conversionRate)
        {
            ArgumentNullException.ThrowIfNull(pair);
            ArgumentNullException.ThrowIfNull(domesticCurve);
            ArgumentNullException.ThrowIfNull(foreignCurve);
            if (!Enum.IsDefined(settlementCurrency)) throw new ArgumentOutOfRangeException(nameof(settlementCurrency));
            if (domesticCurve.ReferenceDate != foreignCurve.ReferenceDate)
                throw new ArgumentException("Domestic and foreign curves must share a reference date.");
            NonNegative(equitySpot, nameof(equitySpot));
            Finite(dividendYield, nameof(dividendYield));
            NonNegative(equityVolatility, nameof(equityVolatility));
            NonNegative(fxVolatility, nameof(fxVolatility));
            Finite(correlation, nameof(correlation));
            if (Math.Abs(correlation) > 1) throw new ArgumentOutOfRangeException(nameof(correlation));
            Positive(conversionRate, nameof(conversionRate));
            Pair = pair;
            SettlementCurrency = settlementCurrency;
            DomesticCurve = domesticCurve;
            ForeignCurve = foreignCurve;
            EquitySpot = equitySpot;
            DividendYield = dividendYield;
            EquityVolatility = equityVolatility;
            FxVolatility = fxVolatility;
            Correlation = correlation;
            ConversionRate = conversionRate;
        }

        double Direction => SettlementCurrency == FxCurrency.Quote ? 1 : -1;

        double Growth(double maturity)
        {
            NonNegative(maturity, nameof(maturity));
            double foreignDf = ForeignCurve.DiscountFactor(maturity);
            Positive(foreignDf, "foreignDiscountFactor");
            double growth = Math.Exp(-(DividendYield + Direction * Correlation * EquityVolatility * FxVolatility) * maturity) / foreignDf;
            Positive(growth, "quantoGrowth");
            return growth;
        }

        /// <summary>Expected terminal equity in foreign units under the domestic pricing measure.</summary>
        public double AdjustedForward(double maturity)
        {
            double forward = EquitySpot * Growth(maturity);
            Finite(forward, "adjustedForward");
            return forward;
        }

        double Discount(double maturity)
        {
            double discount = DomesticCurve.DiscountFactor(maturity);
            Positive(discount, "domesticDiscountFactor");
            double scale = ConversionRate * discount;
            Positive(scale, "discountedConversion");
            return scale;
        }

        EquityQuantoResult Result(double price, double forwardDelta, double growth, double maturity)
        {
            double delta = forwardDelta * growth;
            double exposure = delta * EquitySpot;
            return new(price, delta, -Direction * Correlation * EquityVolatility * maturity * exposure,
                -Direction * EquityVolatility * FxVolatility * maturity * exposure);
        }

        /// <summary>PV and risk of the long payoff ConversionRate * (S(T) - strike), settled at maturity.</summary>
        public EquityQuantoResult Forward(double strike, double maturity)
        {
            NonNegative(strike, nameof(strike));
            double growth = Growth(maturity), scale = Discount(maturity);
            double forward = EquitySpot * growth;
            Finite(forward, "adjustedForward");
            return Result(scale * (forward - strike), scale, growth, maturity);
        }

        /// <summary>
        /// PV and risk of ConversionRate * max(sign * (S(T) - strike), 0). Uses the existing Black-76 engine.
        /// At expiry or zero equity volatility, the engine's intrinsic-value delta convention applies.
        /// </summary>
        public EquityQuantoResult Option(OptionType type, double strike, double maturity)
        {
            double growth = Growth(maturity), scale = Discount(maturity);
            var black = Black76.Greeks(type, EquitySpot * growth, strike, 0, maturity, EquityVolatility);
            return Result(scale * black.Price, scale * black.Delta, growth, maturity);
        }

        static void Finite(double value, string name)
        {
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(name, "Must be finite.");
        }
        static void NonNegative(double value, string name)
        {
            if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(name, "Must be finite and non-negative.");
        }
        static void Positive(double value, string name)
        {
            if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(name, "Must be finite and positive.");
        }
    }
}
