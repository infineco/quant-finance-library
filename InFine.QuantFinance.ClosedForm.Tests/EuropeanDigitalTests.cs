using System;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    public class EuropeanDigitalTests
    {
        // Absolute price error for sums and differences of legs of order 100 to 300.
        // Allow several ulps of cancellation even when the replicated option is worth nearly zero.
        static void Close(double expected, double actual, double tolerance = 3e-13)
        {
            Assert.True(Math.Abs(expected - actual) <= tolerance,
                $"Expected {expected:R}, got {actual:R} (absolute tolerance {tolerance:R})");
        }

        [Fact]
        public void ComplementaryPayoffsAndVanillaReplication()
        {
            const double spot = 100, payout = 7.5;
            foreach (double strike in new[] { 20.0, 99.999999, 100, 100.000001, 300 })
                foreach (var (t, r, q, vol) in new[] {
                (1.0 / 365, -0.01, 0.02, 0.12), (0.75, 0.04, 0.0, 0.25), (5.0, -0.02, 0.035, 0.4) })
                {
                    double cc = EuropeanDigital.CashOrNothing(OptionType.Call, spot, strike, t, r, q, vol, payout);
                    double cp = EuropeanDigital.CashOrNothing(OptionType.Put, spot, strike, t, r, q, vol, payout);
                    double ac = EuropeanDigital.AssetOrNothing(OptionType.Call, spot, strike, t, r, q, vol);
                    double ap = EuropeanDigital.AssetOrNothing(OptionType.Put, spot, strike, t, r, q, vol);

                    Close(payout * Math.Exp(-r * t), cc + cp);
                    Close(spot * Math.Exp(-q * t), ac + ap);
                    Close(BlackScholes.Price(OptionType.Call, spot, strike, t, r, q, vol), ac - strike * cc / payout);
                    Close(BlackScholes.Price(OptionType.Put, spot, strike, t, r, q, vol), strike * cp / payout - ap);
                }
        }

        [Fact]
        public void UnitCashMatchesConvergedVanillaStrikeSpread()
        {
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
                foreach (double strike in new[] { 80.0, 100, 115 })
                {
                    double Price(double k) => BlackScholes.Price(type, 100, k, 0.75, -0.01, 0.02, 0.25);
                    double Spread(double h) => (int)type * (Price(strike - h) - Price(strike + h)) / (2 * h);
                    // The centred spread has O(h^2) bias. Richardson cancels it. Check another halving
                    // before comparing prices. 2e-10 absolute allows for cancellation in the differences.
                    double Estimate(double h) => (4 * Spread(h / 2) - Spread(h)) / 3;
                    double refined = Estimate(0.05);
                    Close(Estimate(0.1), refined, 2e-10);
                    Close(refined, EuropeanDigital.CashOrNothing(type, 100, strike, 0.75, -0.01, 0.02, 0.25, 1), 2e-10);
                }
        }

        [Fact]
        public void DeepTailsRemainNonzero()
        {
            // With spot 1 and strike exp(+/-2), the two tail arguments are -9.9 and -10.1.
            // mpmath (50 digits): erfc(x / sqrt(2)) / 2. Relative error allows for rounding
            // in log and exp amplified in the tail. An absolute floor would let zero pass.
            const double tail99 = 2.0813752194932135e-23, tail101 = 2.7621094717645068e-24;
            Close(tail101, EuropeanDigital.CashOrNothing(OptionType.Call, 1, Math.Exp(2), 1, 0, 0, 0.2, 1), tail101 * 1e-13);
            Close(tail99, EuropeanDigital.AssetOrNothing(OptionType.Call, 1, Math.Exp(2), 1, 0, 0, 0.2), tail99 * 1e-13);
            Close(tail99, EuropeanDigital.CashOrNothing(OptionType.Put, 1, Math.Exp(-2), 1, 0, 0, 0.2, 1), tail99 * 1e-13);
            Close(tail101, EuropeanDigital.AssetOrNothing(OptionType.Put, 1, Math.Exp(-2), 1, 0, 0, 0.2), tail101 * 1e-13);
        }

        [Fact]
        public void DeterministicPayoffsSplitExactTies()
        {
            const double r = -0.01, q = 0.04;
            void Check(double spot, double strike, double t, double vol, double callWeight)
            {
                foreach (var type in new[] { OptionType.Call, OptionType.Put })
                {
                    double weight = type == OptionType.Call ? callWeight : 1 - callWeight;
                    Close(weight * 8 * Math.Exp(-r * t), EuropeanDigital.CashOrNothing(type, spot, strike, t, r, q, vol, 8));
                    Close(weight * spot * Math.Exp(-q * t), EuropeanDigital.AssetOrNothing(type, spot, strike, t, r, q, vol));
                }
            }

            Check(100, 99, 0, 0.2, 1);
            Check(100, 100, 0, 0.2, 0.5);
            Check(100, 101, 0, 0.2, 0);
            double forward = 100 * Math.Exp(r - q);
            Check(100, Math.BitDecrement(forward), 1, 0, 1);
            Check(100, forward, 1, 0, 0.5);
            Check(100, Math.BitIncrement(forward), 1, 0, 0);
            Check(0, 100, 1, 0.2, 0);
            Check(100, 0, 1, 0.2, 1);
            Check(0, 0, 1, 0.2, 0.5);
        }

        [Fact]
        public void HostAndScalarKernelsAgreeExactlyOnCpu()
        {
            // Same arithmetic on the same host, so no tolerance is needed.
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
                foreach (double spot in new[] { 0.0, 40, 100, 160 })
                    foreach (double t in new[] { 0.0, 0.25, 2 })
                        foreach (double vol in new[] { 0.0, 0.3 })
                        {
                            Assert.Equal(EuropeanDigitalKernels.AssetOrNothing((int)type, spot, 100, t, -0.02, 0.01, vol),
                                EuropeanDigital.AssetOrNothing(type, spot, 100, t, -0.02, 0.01, vol));
                            foreach (double payout in new[] { 0.0, 1, 12.5 })
                            {
                                double cash = EuropeanDigital.CashOrNothing(type, spot, 100, t, -0.02, 0.01, vol, payout);
                                Assert.Equal(EuropeanDigitalKernels.CashOrNothing((int)type, spot, 100, t, -0.02, 0.01, vol, payout), cash);
                                if (payout == 0) Assert.Equal(0.0, cash);
                            }
                        }
        }

        [Fact]
        public void HostRejectsInvalidInputs()
        {
            void Reject(string name, OptionType type = OptionType.Call, double spot = 100, double strike = 100,
                double t = 1, double r = 0, double q = 0, double vol = 0.2)
            {
                Assert.Throws<ArgumentOutOfRangeException>(name, () => EuropeanDigital.CashOrNothing(type, spot, strike, t, r, q, vol, 1));
                Assert.Throws<ArgumentOutOfRangeException>(name, () => EuropeanDigital.AssetOrNothing(type, spot, strike, t, r, q, vol));
            }

            Reject("type", type: (OptionType)0);
            Reject("spot", spot: -1);
            Reject("strike", strike: -1);
            Reject("maturity", t: -1);
            Reject("volatility", vol: -1);
            Reject("rate", r: double.PositiveInfinity);
            Reject("dividendYield", q: double.NaN);
            foreach (double payout in new[] { -1, double.NaN, double.PositiveInfinity })
                Assert.Throws<ArgumentOutOfRangeException>("payout",
                    () => EuropeanDigital.CashOrNothing(OptionType.Call, 100, 100, 1, 0, 0, 0.2, payout));
        }
    }
}
