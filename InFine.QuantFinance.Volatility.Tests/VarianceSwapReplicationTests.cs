using System;
using System.Linq;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;
using Xunit;
using static InFine.QuantFinance.Volatility.Tests.TestHelpers;

namespace InFine.QuantFinance.Volatility.Tests
{
    public class VarianceSwapReplicationTests
    {
        static readonly VolatilitySurface Flat = new SviVolatilitySurface(new ConstantForwardCurve(100),
            new[] { 1.0 }, new[] { new SviRawParameters(0.04, 0, 0, 0, 1) });

        static double[] Grid(double forward, double wing, int intervals) =>
            ArbitrageChecks.Grid(-wing, wing, intervals + 1).Select(k => forward * Math.Exp(k)).ToArray();

        [Fact]
        public void NonUniformStripPricesTheForwardOnceAndReconcilesToItsPresentValue()
        {
            const double t = 0.5, df = 0.97;
            var strip = VarianceSwapReplication.Replicate(Flat, t, df, new double[] { 70, 95, 110, 150 });
            var explicitAtm = VarianceSwapReplication.Replicate(Flat, t, df, new double[] { 70, 95, 100, 110, 150 });
            Assert.Equal(explicitAtm.Options, strip.Options);
            Assert.Equal(70, strip.LowerStrike);
            Assert.Equal(150, strip.UpperStrike);
            Assert.Equal(Math.Log(150.0 / 110), strip.MaxLogGap, 14);
            Assert.Equal(new double[] { 12.5, 15, 7.5, 25, 20 }, strip.Options.Select(o => o.Width));
            foreach (var o in strip.Options)
            {
                Assert.Equal(o.Strike < 100 ? OptionType.Put : OptionType.Call, o.Type);
                Assert.Equal(Black76.Price(o.Type, 100, o.Strike, df, t, 0.2), o.Price, 12);
                Assert.Equal(2 * o.Width / (t * o.Strike * o.Strike), o.Quantity, 14);
                Assert.Equal(o.Quantity * o.Price / df, o.Contribution, 14);
            }
            // Only rounding changes when discounting the total instead of each contribution.
            Assert.Equal(strip.Options.Sum(o => o.Contribution), strip.FairVariance, 14);
            Assert.Equal(strip.Options.Sum(o => o.Quantity * o.Price), strip.FairVariance * df, 14);
        }

        [Fact]
        public void FlatTwentyPercentConvergesToFourPercentVariance()
        {
            // Six months. Separate truncation (same log step) from quadrature (same cutoffs).
            double Value(double wing, int intervals) =>
                VarianceSwapReplication.Replicate(Flat, 0.5, 0.985, Grid(100, wing, intervals)).FairVariance;
            double narrow = Value(0.25, 256);
            double coarse = Value(1, 128);
            double fine = Value(1, 1024);
            Assert.True(narrow < 0.04 - 1e-5);
            Assert.True(Math.Abs(fine - 0.04) < Math.Abs(coarse - 0.04));
            Close(0.04, fine, 0, 1e-5, "absolute variance budget including both truncated wings");
        }

        [Fact]
        public void DividendSviMatchesTheExpectedLogReturnFromItsDensity()
        {
            var today = new DateOnly(2026, 1, 15);
            var funding = new FlatForward(today, 0.04, DayCounter.Actual365Fixed);
            var dividends = new FlatForward(today, 0.015, DayCounter.Actual365Fixed);
            var forwards = new SpotForwardCurve(100, funding, dividends);
            var smile = new SviRawParameters(0.032, 0.04, -0.45, 0, 0.2);
            var surface = new SviVolatilitySurface(forwards, new[] { 1.0 }, new[] { smile });
            VarianceSwapReplication Strip(int intervals) => VarianceSwapReplication.Replicate(surface, 1,
                funding.DiscountFactor(1.0), Grid(forwards.Forward(1), 2, intervals));
            var coarse = Strip(2048);
            var fine = Strip(4096);
            Assert.Equal(100 * Math.Exp(0.025), fine.Forward, 11);

            // Independent log contract -2 E[log(S_T/F)] / T. Integrate the analytic density
            // on a much wider domain by midpoints, without option prices or strike weights.
            double Reference(double wing, double step)
            {
                double sum = 0;
                int count = (int)(wing / step);
                for (int i = -count; i < count; i++)
                {
                    double k = (i + 0.5) * step;
                    sum += k * ArbitrageChecks.RiskNeutralDensity(smile, k);
                }
                return -2 * sum * step;
            }

            double reference = Reference(8, 0.001);
            Close(reference, Reference(4, 0.002), 0, 1e-10, "density integration convergence");
            // Second-order quadrature: halving the ~0.002 log step should remove ~3/4 of its error.
            Close(fine.FairVariance, coarse.FairVariance, 0, 1e-6, "absolute refinement change");
            Close(reference, fine.FairVariance, 0, 3e-7, "fine grid including SVI tail loss");
        }

        [Fact]
        public void RequiresValidInputsAndBothWings()
        {
            foreach (double[] grid in new[]
            {
                Array.Empty<double>(), new double[] { 90, 100 }, new double[] { 100, 110 },
                new double[] { 80, 90, 95 }, new double[] { 90, 90, 110 }, new double[] { 90, 85, 110 },
                new double[] { 0, 90, 110 }, new double[] { 90, double.NaN, 110 }, new double[] { 90, 110, double.PositiveInfinity }
            })
                Assert.Throws<ArgumentException>(() => VarianceSwapReplication.Replicate(Flat, 1, 1, grid));

            double[] valid = { 90, 110 };
            foreach (double bad in new[] { 0, -1, double.NaN, double.PositiveInfinity })
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => VarianceSwapReplication.Replicate(Flat, bad, 1, valid));
                Assert.Throws<ArgumentOutOfRangeException>(() => VarianceSwapReplication.Replicate(Flat, 1, bad, valid));
            }
        }
    }
}
