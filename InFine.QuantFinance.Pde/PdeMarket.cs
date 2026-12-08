using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// A discrete dividend: at <see cref="Time"/> the stock goes ex-dividend and falls from <c>S</c> to
    /// <c>S (1 - Proportion) - Cash</c>. This is the "spot" model of QuantLib 1.44's <c>FdBlackScholesVanillaEngine</c> with
    /// a dividend schedule (<c>FixedDividend</c> and <c>FractionalDividend</c>): the volatility applies to the quoted stock
    /// itself, the stock process is Black-Scholes between dividends and jumps down on the ex-date, and the option payoff
    /// is a function of the quoted stock. (The alternative, an escrowed-dividend model in which the volatility applies to
    /// <c>S</c> minus the present value of the dividends, is not implemented.)
    /// </summary>
    public readonly struct Dividend
    {
        /// <summary>Creates a dividend.</summary>
        /// <param name="time">Ex-dividend time in years from valuation.</param>
        /// <param name="cash">Cash amount per share, non-negative.</param>
        /// <param name="proportion">Fraction of the stock price, in <c>[0, 1)</c>.</param>
        /// <exception cref="ArgumentOutOfRangeException">An argument is out of range.</exception>
        public Dividend(double time, double cash, double proportion = 0.0)
        {
            if (!double.IsFinite(time))
                throw new ArgumentOutOfRangeException(nameof(time), time, "The dividend time must be finite.");
            if (!(cash >= 0.0) || !double.IsFinite(cash))
                throw new ArgumentOutOfRangeException(nameof(cash), cash, "The cash amount must be finite and non-negative.");
            if (!(proportion >= 0.0) || !(proportion < 1.0))
                throw new ArgumentOutOfRangeException(nameof(proportion), proportion, "The proportion must be in [0, 1).");
            Time = time;
            Cash = cash;
            Proportion = proportion;
        }

        /// <summary>Ex-dividend time in years from valuation.</summary>
        public double Time { get; }

        /// <summary>Cash amount per share.</summary>
        public double Cash { get; }

        /// <summary>Fraction of the stock price paid in addition to <see cref="Cash"/>.</summary>
        public double Proportion { get; }
    }

    /// <summary>
    /// The market seen by the finite-difference engines: the spot, the volatility function, the deterministic short rate
    /// and dividend yield, and the discrete dividends. Immutable. Dividends at or before time 0 are ignored (already paid) and
    /// so are those at or after the maturity of the priced option (the payoff is on the cum-dividend stock at expiry).
    /// </summary>
    public sealed class PdeMarket
    {
        /// <summary>Creates a market.</summary>
        /// <param name="spot">Spot, positive and finite.</param>
        /// <param name="volatility">The volatility function, see <see cref="LocalVolatility"/>.</param>
        /// <param name="rate">Short rate.</param>
        /// <param name="dividendYield">Continuous dividend yield.</param>
        /// <param name="dividends">Discrete dividends, in any order; null for none.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="spot"/> is not positive.</exception>
        public PdeMarket(double spot, LocalVolatility volatility, IRateFunction rate, IRateFunction dividendYield,
            IReadOnlyList<Dividend>? dividends = null)
        {
            if (!(spot > 0.0) || !double.IsFinite(spot))
                throw new ArgumentOutOfRangeException(nameof(spot), spot, "The spot must be positive and finite.");
            Spot = spot;
            Volatility = volatility ?? throw new ArgumentNullException(nameof(volatility));
            Rate = rate ?? throw new ArgumentNullException(nameof(rate));
            DividendYield = dividendYield ?? throw new ArgumentNullException(nameof(dividendYield));
            var list = new List<Dividend>();
            if (dividends != null) list.AddRange(dividends);
            list.Sort((a, b) => a.Time.CompareTo(b.Time));
            Dividends = list;
        }

        /// <summary>A Black-Scholes market: constant rate, yield and volatility.</summary>
        public static PdeMarket BlackScholes(double spot, double rate, double dividendYield, double volatility,
            IReadOnlyList<Dividend>? dividends = null)
            => new PdeMarket(spot, LocalVolatilities.Constant(volatility), new FlatRate(rate), new FlatRate(dividendYield), dividends);

        /// <summary>Spot.</summary>
        public double Spot { get; }

        /// <summary>The volatility function.</summary>
        public LocalVolatility Volatility { get; }

        /// <summary>The short rate.</summary>
        public IRateFunction Rate { get; }

        /// <summary>The continuous dividend yield.</summary>
        public IRateFunction DividendYield { get; }

        /// <summary>Discrete dividends sorted by time.</summary>
        public IReadOnlyList<Dividend> Dividends { get; }
    }
}
