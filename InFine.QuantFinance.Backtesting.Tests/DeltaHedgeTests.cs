using System;
using System.Linq;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.Backtesting.Tests
{
    public class DeltaHedgeTests
    {
        // Absolute tolerance for cash near zero. Allows rounding of the hand calculations and double arithmetic
        // on notionals of order 100, well below a cent even after 252 funding periods.
        private static void Close(double expected, double actual, double tolerance = 1e-12) =>
            Assert.InRange(Math.Abs(expected - actual), 0, tolerance);

        [Theory]
        [InlineData(OptionType.Call, 120)]
        [InlineData(OptionType.Put, 80)]
        public void ReconcileEveryCashFlow(OptionType type, double terminal)
        {
            // Annual periods. Choose sigma so d1 = 0 at both trades. Hence |delta| = 0.5 * 0.8^years.
            // Cash earns 10% and dividends are signed opening stock value times log(1.25).
            double r = Math.Log(1.1), q = Math.Log(1.25);
            var hedge = new DeltaHedge(type, 100, 100, 2, r, q, Math.Sqrt(2 * (q - r)), 0.01, premium: 10);
            double[] spots = { 100, terminal };
            HedgeLedgerEntry[] ledger = hedge.Ledger(spots);
            Assert.Equal(3, ledger.Length);

            void Row(int t, double interest, double dividend, double trade, double shares, double fee, double cash)
            {
                HedgeLedgerEntry row = ledger[t];
                Assert.Equal(t, row.Step);
                Close(t == 2 ? terminal : 100, row.Spot);
                Close(t == 0 ? 10 : 0, row.Premium);
                Close(interest, row.Interest);
                Close(dividend, row.Dividend);
                Close(trade, row.Trade);
                Close(shares, row.Shares);
                Close(fee, row.Fee);
                Close(t == 2 ? -20 : 0, row.Settlement);
                Close(cash, row.Cash);
            }

            if (type == OptionType.Call)
            {
                Row(0, 0, 0, 0.32, 0.32, 0.32, -22.32);
                Row(1, -2.232, 32 * q, 0.08, 0.4, 0.08, -25.4914063579453);
                Row(2, -2.54914063579453, 40 * q, -0.4, 0, 0.48, 8.40519505882857);
            }
            else
            {
                Row(0, 0, 0, -0.32, -0.32, 0.32, 41.68);
                Row(1, 4.168, -32 * q, -0.08, -0.4, 0.08, 46.6274063579453);
                Row(2, 4.66274063579453, -40 * q, 0.4, 0, 0.32, -9.95559505882856);
            }
            HedgeResult batch = hedge.Simulate(spots, 1);
            Close(ledger[2].Cash, batch.Pnl[0]);
            Close(type == OptionType.Call ? 0.88 : 0.72, batch.Fees[0]);
        }

        [Theory]
        [InlineData(OptionType.Call)]
        [InlineData(OptionType.Put)]
        public void HoldingsMatchPriceSlopesAlongThePath(OptionType type)
        {
            var hedge = new DeltaHedge(type, 99, 104, 0.75, -0.01, 0.03, 0.26);
            HedgeLedgerEntry[] ledger = hedge.Ledger(new double[] { 117, 90, 106 });
            for (int t = 0; t < 3; ++t)
            {
                double Price(double s) => BlackScholes.Price(type, s, 104, 0.75 - 0.25 * t, -0.01, 0.03, 0.26);
                // Central differences at a relative bump around 1e-5. Allow truncation and cancellation.
                const double h = 0.001;
                double spot = ledger[t].Spot;
                Close((Price(spot + h) - Price(spot - h)) / (2 * h), ledger[t].Shares, 1e-9);
            }
        }

        [Fact]
        public void TailUsesLossesAndIncludesFractionalBoundaryMass()
        {
            // d1 = 0, buy half a share. Choose premium to leave -40 cash after funding.
            var hedge = new DeltaHedge(OptionType.Call, 100, 100, 1, -0.02, 0, 0.2,
                premium: 50 - 40 * Math.Exp(0.02));
            HedgeResult result = hedge.Simulate(new double[] { 80, 90, 100, 140 }, 4);
            // Gains 0, 5, 10, -10. Worst 37.5% includes half of the zero.
            HedgeStatistics s = result.Statistics(0.625);
            Close(1.25, s.Mean);
            Close(Math.Sqrt(56.25 - 1.25 * 1.25), s.StandardDeviation);
            Close(7.5, s.Rmse);
            Close(-8.5, s.P05);
            Close(2.5, s.Median);
            Close(9.25, s.P95);
            Close(0, s.TailRisk.Var);
            Close(10 / 1.5, s.TailRisk.ExpectedShortfall);
            Close(0, s.MeanFees);
        }

        [Fact]
        public void SharedPathsPreserveSpotsAndExposeTheCostOfMoreFrequentTrading()
        {
            const int paths = 20_000, days = 252;
            var returns = HedgePaths.LogReturns(paths, days, 1, 0.02, 0, 0.2, 38);
            var daily = HedgePaths.Spots(100, returns, paths, days);
            var free = new DeltaHedge(OptionType.Call, 100, 100, 1, 0.02, 0, 0.2);
            var paid = new DeltaHedge(OptionType.Call, 100, 100, 1, 0.02, 0, 0.2, 0.0005);
            // 100 Phi(0.2) - 50 exp(-0.02), from the analytic call at d2 = 0.
            Close(8.91603727857254, free.Premium);
            double previousError = double.PositiveInfinity, previousFees = 0;
            foreach (int steps in new[] { 12, 63, 252 })
            {
                double[] panel = steps == days ? daily : HedgePaths.Spots(100, returns, paths, steps);
                for (int t = 1; t <= steps; ++t)
                    Assert.True(panel.AsSpan((t - 1) * paths, paths)
                        .SequenceEqual(daily.AsSpan((t * days / steps - 1) * paths, paths)));

                HedgeResult a = free.Simulate(panel, paths), b = paid.Simulate(panel, paths);
                HedgeStatistics s = a.Statistics(), costs = b.Statistics();
                // Under risk-neutral drift the funded frictionless hedge has zero expected gain.
                // Six Monte Carlo standard errors allow sampling noise at each frequency.
                Close(0, s.Mean, 6 * s.StandardDeviation / Math.Sqrt(paths));
                Assert.True(s.Rmse < previousError);
                Assert.True(costs.MeanFees > previousFees);
                previousError = s.Rmse;
                previousFees = costs.MeanFees;
                for (int p = 0; p < paths; ++p)
                {
                    Assert.Equal(0.0, a.Fees[p]);
                    // Every fee is funded for between zero and one year. Allow accumulated cancellation.
                    Assert.InRange(a.Pnl[p] - b.Pnl[p], b.Fees[p] - 1e-10, b.Fees[p] * Math.Exp(0.02) + 1e-10);
                }
            }
        }

        [Fact]
        public void MispricedVolatilityProducesReproducibleLosses()
        {
            const int paths = 4096;
            var hedge = new DeltaHedge(OptionType.Call, 100, 100, 1, 0.02, 0, 0.20);
            HedgeResult Run() => hedge.Simulate(HedgePaths.Spots(100,
                HedgePaths.LogReturns(paths, 252, 1, 0.02, 0, 0.25, 38), paths, 63), paths);
            HedgeResult first = Run();
            Assert.Equal(first.Pnl, Run().Pnl);
            // The self-financing stock strategy has zero expected discounted gain regardless of hedge delta.
            double fair = BlackScholes.Price(OptionType.Call, 100, 100, 1, 0.02, 0, 0.25);
            HedgeStatistics s = first.Statistics();
            Assert.True(s.Mean < 0);
            Close((hedge.Premium - fair) * Math.Exp(0.02), s.Mean, 6 * s.StandardDeviation / Math.Sqrt(paths));
        }

        [Fact]
        public void RejectsIncompleteGridsAndInvalidMarketInputs()
        {
            var hedge = new DeltaHedge(OptionType.Put, 100, 100, 1, 0.02, 0, 0.2);
            Assert.Throws<ArgumentException>(() => HedgePaths.Spots(100, new double[252], 1, 13));
            Assert.Throws<ArgumentException>(() => hedge.Simulate(new double[3], 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => hedge.Ledger(new[] { double.NaN }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new DeltaHedge(OptionType.Put, 100, 100, 1, 0, 0, 0.2, -0.01));
        }
    }
}
