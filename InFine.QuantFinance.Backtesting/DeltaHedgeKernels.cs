using System;
using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Backtesting
{
    /// <summary>
    /// Allocation-free hedge accounting. Wrap an instance with HybRunner to launch the static entry point.
    /// Inputs must satisfy the host contract of <see cref="DeltaHedge"/>. All money amounts are per written option.
    /// </summary>
    public sealed class DeltaHedgeKernels
    {
        // At inception cash already includes the premium and shares are zero. At expiry trade to zero.
        [Kernel]
        internal static double Rebalance(int sign, double strike, double rate, double yieldRate, double volatility,
            double feeRate, double remaining, double interestRate, double dividendRate, double previousSpot,
            double spot, double cash, double shares, out double interest, out double dividend, out double target,
            out double trade, out double fee, out double settlement)
        {
            interest = cash * interestRate;
            dividend = shares * previousSpot * dividendRate;
            settlement = 0.0;
            target = 0.0;
            if (remaining > 0.0)
            {
                double d1 = (Math.Log(spot / strike) + (rate - yieldRate + 0.5 * volatility * volatility) * remaining)
                    / (volatility * Math.Sqrt(remaining));
                target = sign * Math.Exp(-yieldRate * remaining) * NormalDistribution.Cdf(sign * d1);
            }
            else
            {
                settlement = -Math.Max(sign * (spot - strike), 0.0);
            }
            trade = target - shares;
            fee = feeRate * Math.Abs(trade * spot);
            return cash + interest + dividend - trade * spot - fee + settlement;
        }

        /// <summary>
        /// Evaluate one path of a time-major panel. Sign is +1 for calls and -1 for puts.
        /// spots[(t - 1) * paths + path] is the ex-dividend spot at t = 1..steps.
        /// Writes terminal gain and nominal cumulative costs at index path in separate output arrays.
        /// </summary>
        [Kernel]
        public static void EvaluatePath(int path, int paths, int steps, double[] spots, int sign, double initialSpot,
            double strike, double maturity, double rate, double yieldRate, double volatility, double feeRate,
            double premium, double[] pnl, double[] fees)
        {
            double dt = maturity / steps;
            double interestRate = Math.Exp(rate * dt) - 1.0;
            double cash = premium, shares = 0.0, total = 0.0, previous = initialSpot;
            for (int t = 0; t <= steps; ++t)
            {
                double spot = t == 0 ? initialSpot : spots[(t - 1) * paths + path];
                double interest, dividend, target, trade, fee, settlement;
                cash = Rebalance(sign, strike, rate, yieldRate, volatility, feeRate, (steps - t) * dt,
                    t == 0 ? 0.0 : interestRate, yieldRate * dt, previous, spot, cash, shares,
                    out interest, out dividend, out target, out trade, out fee, out settlement);
                total += fee;
                shares = target;
                previous = spot;
            }
            pnl[path] = cash;
            fees[path] = total;
        }

        /// <summary>Grid-stride batch of <see cref="EvaluatePath"/>. Each output has length paths.</summary>
        [EntryPoint("DeltaHedge_SimulatePaths")]
        public static void SimulatePaths(int paths, int steps, double[] spots, int sign, double initialSpot,
            double strike, double maturity, double rate, double yieldRate, double volatility, double feeRate,
            double premium, double[] pnl, double[] fees)
        {
            for (int p = threadIdx.x + blockIdx.x * blockDim.x; p < paths; p += blockDim.x * gridDim.x)
                EvaluatePath(p, paths, steps, spots, sign, initialSpot, strike, maturity, rate, yieldRate,
                    volatility, feeRate, premium, pnl, fees);
        }
    }
}
