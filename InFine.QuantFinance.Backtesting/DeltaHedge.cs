using System;
using System.Linq;
using System.Threading.Tasks;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Risk;

namespace InFine.QuantFinance.Backtesting
{
    /// <summary>
    /// Post-trade snapshot. Trade is signed shares bought, Shares the resulting position, Fee a positive expense.
    /// Premium, Interest, Dividend and Settlement are signed cash flows from the writer's perspective.
    /// </summary>
    public readonly record struct HedgeLedgerEntry(int Step, double Spot, double Premium, double Interest,
        double Dividend, double Trade, double Shares, double Fee, double Settlement, double Cash);

    /// <summary>
    /// Terminal P&amp;L statistics in currency units (gain positive). Standard deviation uses denominator N.
    /// TailRisk reports losses at Confidence. MeanFees averages nominal cumulative fees across paths.
    /// </summary>
    public readonly record struct HedgeStatistics(double Mean, double StandardDeviation, double Rmse,
        double P05, double Median, double P95, double Confidence, VarEs TailRisk, double MeanFees);

    /// <summary>Terminal cash and undiscounted cumulative trading costs, indexed by path.</summary>
    public sealed class HedgeResult
    {
        internal HedgeResult(int paths)
        {
            Pnl = new double[paths];
            Fees = new double[paths];
        }

        public double[] Pnl { get; }
        public double[] Fees { get; }

        /// <summary>Type-7 P&amp;L quantiles and empirical loss VaR and ES at the specified confidence in (0, 1).</summary>
        public HedgeStatistics Statistics(double confidence = 0.95)
        {
            VarEs tail = HistoricalRisk.Measures(Pnl, confidence);
            double mean = Pnl.Average();
            double variance = Pnl.Average(x => (x - mean) * (x - mean));
            return new HedgeStatistics(mean, Math.Sqrt(variance), Math.Sqrt(Pnl.Average(x => x * x)),
                BootstrapResult.Quantile(Pnl, 0.05), BootstrapResult.Quantile(Pnl, 0.5),
                BootstrapResult.Quantile(Pnl, 0.95), confidence, tail, Fees.Average());
        }
    }

    /// <summary>
    /// Discrete Black-Scholes delta hedge of one written European option, with equal time intervals.
    /// Supply ex-dividend spot observations after inception, including maturity. Both borrowing and lending
    /// accrue at the same continuous rate. Dividends use the previous holding and spot times q dt.
    /// </summary>
    public sealed class DeltaHedge
    {
        private readonly int _sign;
        private readonly double _spot, _strike, _maturity, _rate, _yield, _volatility, _feeRate;

        /// <summary>
        /// Spot, strike, maturity (years) and hedge volatility must be positive. Rate, dividend yield and
        /// volatility are annualised. Fee rate is a fraction of absolute stock notional (0.0005 for 5 bp).
        /// The premium defaults to the model price at hedge volatility.
        /// </summary>
        public DeltaHedge(OptionType type, double spot, double strike, double maturity, double rate,
            double dividendYield, double hedgeVolatility, double feeRate = 0.0, double? premium = null)
        {
            if (spot <= 0) throw new ArgumentOutOfRangeException(nameof(spot));
            if (strike <= 0) throw new ArgumentOutOfRangeException(nameof(strike));
            if (maturity <= 0) throw new ArgumentOutOfRangeException(nameof(maturity));
            if (hedgeVolatility <= 0) throw new ArgumentOutOfRangeException(nameof(hedgeVolatility));
            if (!double.IsFinite(feeRate) || feeRate < 0) throw new ArgumentOutOfRangeException(nameof(feeRate));
            // Validate type and finite model inputs even when a traded premium is supplied.
            double price = BlackScholes.Price(type, spot, strike, maturity, rate, dividendYield, hedgeVolatility);
            Premium = premium ?? price;
            if (!double.IsFinite(Premium) || Premium < 0) throw new ArgumentOutOfRangeException(nameof(premium));
            _sign = (int)type;
            _spot = spot;
            _strike = strike;
            _maturity = maturity;
            _rate = rate;
            _yield = dividendYield;
            _volatility = hedgeVolatility;
            _feeRate = feeRate;
        }

        /// <summary>Cash received at inception before trading.</summary>
        public double Premium { get; }

        /// <summary>Audit one path, including the opening hedge and the final liquidation and cash settlement.</summary>
        public HedgeLedgerEntry[] Ledger(double[] spots)
        {
            int steps = Validate(spots, 1);
            var ledger = new HedgeLedgerEntry[steps + 1];
            double dt = _maturity / steps;
            double interestRate = Math.Exp(_rate * dt) - 1.0;
            double cash = Premium, shares = 0.0, previous = _spot;
            for (int t = 0; t <= steps; ++t)
            {
                double spot = t == 0 ? _spot : spots[t - 1];
                cash = DeltaHedgeKernels.Rebalance(_sign, _strike, _rate, _yield, _volatility, _feeRate,
                    (steps - t) * dt, t == 0 ? 0.0 : interestRate, _yield * dt, previous, spot, cash, shares,
                    out double interest, out double dividend, out double target, out double trade,
                    out double fee, out double settlement);
                ledger[t] = new HedgeLedgerEntry(t, spot, t == 0 ? Premium : 0.0, interest, dividend,
                    trade, target, fee, settlement, cash);
                previous = spot;
                shares = target;
            }
            return ledger;
        }

        /// <summary>
        /// Evaluate a time-major panel on the CPU. Each successive row contains paths spots at one date.
        /// Use <see cref="HedgePaths"/> to build panels from shared daily increments.
        /// </summary>
        public HedgeResult Simulate(double[] spots, int paths)
        {
            int steps = Validate(spots, paths);
            var result = new HedgeResult(paths);
            Parallel.For(0, paths, p => DeltaHedgeKernels.EvaluatePath(p, paths, steps, spots, _sign,
                _spot, _strike, _maturity, _rate, _yield, _volatility, _feeRate, Premium, result.Pnl, result.Fees));
            return result;
        }

        private static int Validate(double[] spots, int paths)
        {
            ArgumentNullException.ThrowIfNull(spots);
            if (paths < 1) throw new ArgumentOutOfRangeException(nameof(paths));
            if (spots.Length == 0 || spots.Length % paths != 0)
                throw new ArgumentException("Expected one or more complete time rows.", nameof(spots));
            foreach (double s in spots)
                if (!double.IsFinite(s) || s <= 0) throw new ArgumentOutOfRangeException(nameof(spots));
            return spots.Length / paths;
        }
    }
}
