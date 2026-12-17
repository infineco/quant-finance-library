using System;
using System.Linq;
using InFine.QuantFinance.Backtesting;
using InFine.QuantFinance.ClosedForm;

const int paths = 20_000, days = 252;
const double spot = 100, strike = 100, maturity = 1, rate = 0.02, hedgeVol = 0.20;
const ulong seed = 38;
Console.WriteLine($"Written call, {paths} paths, seed {seed}, hedge vol {hedgeVol:P0}");
Console.WriteLine("realised steps bp      mean       std      RMSE       p05    median       p95     VaR95      ES95      fees");
foreach (double realisedVol in new[] { 0.20, 0.25 })
{
    double[] returns = HedgePaths.LogReturns(paths, days, maturity, rate, 0, realisedVol, seed);
    double[] daily = HedgePaths.Spots(spot, returns, paths, days);
    foreach (int steps in new[] { 12, 63, 252 })
    {
        double[] panel = steps == days ? daily : HedgePaths.Spots(spot, returns, paths, steps);
        for (int p = 0; p < paths; ++p)
            if (panel[(steps - 1) * paths + p] != daily[(days - 1) * paths + p])
                throw new InvalidOperationException($"Terminal spot differs on path {p}.");

        foreach (int bp in new[] { 0, 5 })
        {
            var hedge = new DeltaHedge(OptionType.Call, spot, strike, maturity, rate, 0, hedgeVol, bp * 0.0001);
            HedgeResult result = hedge.Simulate(panel, paths);
            // Independently carry each external cash flow on path zero to maturity, ignoring ledger interest.
            var ledger = hedge.Ledger(Enumerable.Range(0, steps).Select(t => panel[t * paths]).ToArray());
            double funded = ledger.Sum(row =>
                (row.Premium + row.Dividend - row.Trade * row.Spot - row.Fee + row.Settlement)
                * Math.Exp(rate * maturity * (steps - row.Step) / steps));
            if (Math.Abs(funded - result.Pnl[0]) > 1e-10)
                throw new InvalidOperationException("Funding mismatch on path zero.");

            HedgeStatistics s = result.Statistics();
            Console.WriteLine($"{realisedVol,8:P0} {steps,5} {bp,2} {s.Mean,9:F5} {s.StandardDeviation,9:F5} " +
                $"{s.Rmse,9:F5} {s.P05,9:F5} {s.Median,9:F5} {s.P95,9:F5} " +
                $"{s.TailRisk.Var,9:F5} {s.TailRisk.ExpectedShortfall,9:F5} {s.MeanFees,9:F5}");
        }
    }
}
Console.WriteLine("Terminal spots match on all paths. Path-zero funding reconciles in every scenario.");
