using System;
using InFine.QuantFinance.Models.Concepts;
using InFine.QuantFinance.Payoffs.Concepts;
using InFine.QuantFinance.Payoffs.Equity;
using InFine.QuantFinance.TestSupport;
using Xunit;
using static InFine.QuantFinance.Payoffs.Equity.SeasonedAsianMath;

namespace InFine.QuantFinance.Payoffs.Tests
{
    public class SeasonedAsianOptionTests
    {
        // Integer spots and binary fractions give exact results. The legacy comparisons also
        // use exact equality because observations are accumulated in precisely the same order.
        [Fact]
        public void ZeroHistoryAndExplicitlyConcatenatedPathsMatchLegacyPricing()
        {
            double[] path = { 999, 112.25, 888, 95.5 };
            double[] full = { 90, 103, 999, 112.25, 888, 95.5 };
            int[] future = { 1, 3 };
            foreach (int sign in new[] { 1, -1 })
                foreach (double strike in new[] { 95.0, 110.0 })
                {
                    Assert.Equal(AsianMath.PathPayoff(path, future, 3, sign, false, false, strike),
                        PathPayoff(path, future, 0, 0, strike, sign));
                    Assert.Equal(AsianMath.PathPayoff(full, new[] { 0, 1, 3, 5 }, 5, sign, false, false, strike),
                        PathPayoff(path, future, 193, 2, strike, sign));
                }
        }

        [Theory]
        [InlineData(180, 0, 2.5)] // (180 + 100 + 110) / 4 = 97.5
        [InlineData(200, 2.5, 0)]
        [InlineData(400, 52.5, 0)] // adjusted strike (4K - H) / 2 = 0
        [InlineData(420, 57.5, 0)] // negative adjusted strike
        public void KnownSumIncludesTodaysFixingOnlyOnce(double knownSum, double call, double put)
        {
            double[] path = { 120, 100, 110 };
            int[] future = { 1, 2 };
            Assert.Equal(call, PathPayoff(path, future, knownSum, 2, 100, 1));
            Assert.Equal(put, PathPayoff(path, future, knownSum, 2, 100, -1));
        }

        [Fact]
        public void FullyObservedOptionNeedsNoPath()
        {
            // Three known fixings averaging 104, no further observations.
            Assert.Equal(4.0, PathPayoff([], [], 312, 3, 100, 1));
            Assert.Equal(6.0, PathPayoff([], [], 312, 3, 110, -1));
        }

        [Fact]
        public void CallPutParityAndMonotonicityHoldAcrossTheStrike()
        {
            double[] path = { 98, 97, 112 };
            double lastCall = 0, lastPut = double.PositiveInfinity;
            for (int sum = 150; sum <= 250; ++sum)
            {
                double call = PathPayoff(path, [1, 2], sum, 2, 100, 1);
                double put = PathPayoff(path, [1, 2], sum, 2, 100, -1);
                Assert.Equal((sum - 191) / 4.0, call - put);
                Assert.True(call >= lastCall && put <= lastPut);
                lastCall = call;
                lastPut = put;
            }
        }

        [Fact]
        public void RejectsInconsistentHistoryAndInvalidPaths()
        {
            double[] path = { 100, 110, 115 };
            Assert.Throws<ArgumentException>(() => PathPayoff(path, [], 0, 0, 100, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => PathPayoff(path, [1], 100, 0, 100, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => PathPayoff(path, [1], 0, -1, 100, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => PathPayoff(path, [1], 100, int.MaxValue, 100, 1));
            foreach (double invalid in new[] { -1.0, double.NaN, double.PositiveInfinity })
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => PathPayoff(path, [1], invalid, 1, 100, 1));
                Assert.Throws<ArgumentException>(() => PathPayoff([100, invalid], [1], 90, 1, 100, 1));
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => PathPayoff(path, [1], 90, 1, double.NaN, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => PathPayoff(path, [1], 90, 1, 100, 0));
            Assert.Throws<ArgumentNullException>(() => PathPayoff(null, [1], 90, 1, 100, 1));
            Assert.Throws<ArgumentNullException>(() => PathPayoff(path, null, 90, 1, 100, 1));
            foreach (int[] invalid in new int[][] { [-1], [0], [3], [1, 1], [2, 1] })
                Assert.Throws<ArgumentException>(() => PathPayoff(path, invalid, 90, 1, 100, 1));
        }

        [HybridizerFact]
        public void KernelDiscountsTheSameSeededPathsAsTheHost()
        {
            const int paths = 256, steps = 6;
            const double rate = 0.03;
            var schedule = new PrecalculatedSchedule(McPaths.Dates(steps, 1.0));
            var discounting = new ConstantRateDiscounting(rate, schedule);
            var spots = new LogBasedSpot<ArrayDoubleSpot>(new ArrayDoubleSpot(paths, steps + 1));
            var premium = new ArrayPremium(paths);
            var sample = new double[paths][];
            var normals = new double[steps];
            for (int p = 0; p < paths; ++p)
            {
                sample[p] = new double[steps + 1];
                McPaths.Gbm((uint)p, steps, 100, rate, 0.01, 0.25, 1, sample[p], normals);
                for (int i = 0; i <= steps; ++i)
                    spots[p, i] = sample[p][i];
            }

            var cases = new (int[] future, double sum, int count)[]
            {
                ([1, 3, 6], 0, 0), ([1, 3, 5], 193, 2), ([2], 320, 2), ([], 312, 3)
            };
            foreach (var (future, sum, count) in cases)
                foreach (int sign in new[] { 1, -1 })
                {
                    var option = new SeasonedAsianOption<ConstantRateDiscounting, LogBasedSpot<ArrayDoubleSpot>, ArrayPremium>(
                        spots, discounting, schedule, premium, future, sum, count, steps, 100, sign);
                    option.Simulate(0, paths);
                    for (int p = 0; p < paths; ++p)
                    {
                        double expected = Math.Exp(-rate) * PathPayoff(sample[p], future, sum, count, 100, sign);
                        // Absolute roundoff from exp(log(spot)) near 100, no sampling error on identical paths.
                        Assert.InRange(Math.Abs(premium[p] - expected), 0.0, 1e-12);
                    }
                }
            spots.Free();
        }

        [HybridizerFact]
        public void FullyObservedKernelDiscountsWithoutReadingAnySpot()
        {
            var schedule = new PrecalculatedSchedule(new[] { 0.0, 0.5 });
            var discounting = new ConstantRateDiscounting(0.04, schedule);
            var premium = new ArrayPremium(1);
            var empty = new Spot { values = new double[1, 0] };
            new SeasonedAsianOption<ConstantRateDiscounting, Spot, ArrayPremium>(
                empty, discounting, schedule, premium, [], 312, 3, 1, 100, 1).Simulate(0, 1);
            Assert.Equal(4 * Math.Exp(-0.02), premium[0]);
        }

        [HybridizerFact]
        public void PaymentMustBeOnTheScheduleAndCoverEveryFixing()
        {
            var schedule = new PrecalculatedSchedule(McPaths.Dates(2, 1.0));
            var discounting = new ConstantRateDiscounting(0.03, schedule);
            var spots = new LogBasedSpot<ArrayDoubleSpot>(new ArrayDoubleSpot(1, 3));
            var premium = new ArrayPremium(1);
            void Create(int maturity) => new SeasonedAsianOption<ConstantRateDiscounting, LogBasedSpot<ArrayDoubleSpot>, ArrayPremium>(
                spots, discounting, schedule, premium, [2], 100, 1, maturity, 100, 1);
            Assert.Throws<ArgumentOutOfRangeException>(() => Create(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Create(3));
            Assert.Throws<ArgumentException>(() => Create(1));
            spots.Free();
        }
    }
}
