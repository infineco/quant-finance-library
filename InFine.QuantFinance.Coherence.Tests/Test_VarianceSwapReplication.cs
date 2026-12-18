using System;
using System.Linq;
using InFine.QuantFinance.Payoffs.Equity;
using InFine.QuantFinance.Volatility;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.Coherence.Tests
{
    public class Test_VarianceSwapReplication
    {
        readonly ITestOutputHelper _output;

        public Test_VarianceSwapReplication(ITestOutputHelper output) => _output = output;

        [Fact]
        public void DailyUncappedPayoffAgreesWithinSamplingAndMonitoringBudgets()
        {
            const int paths = 16384, steps = 252;
            const double sigma = 0.20, rate = 0.06, dividend = 0.01, dt = 1.0 / steps;
            const double variance = sigma * sigma, drift = rate - dividend - variance / 2;
            double forward = 100 * Math.Exp(rate - dividend);
            var flat = new SviVolatilitySurface(new ConstantForwardCurve(forward), new[] { 1.0 },
                new[] { new SviRawParameters(variance, 0, 0, 0, 1) });
            double[] strikes = ArbitrageChecks.Grid(-1.5, 1.5, 3001).Select(k => forward * Math.Exp(k)).ToArray();
            double strike = VarianceSwapReplication.Replicate(flat, 1, Math.Exp(-rate), strikes).FairVariance;

            var normals = new double[steps];
            var spots = new double[steps + 1];
            spots[0] = 100;
            double sum = 0;
            for (uint path = 0; path < paths; path++)
            {
                PhiloxNormals.FillPath(37, path, 0, normals, steps);
                for (int i = 0; i < steps; i++)
                    spots[i + 1] = spots[i] * Math.Exp(drift * dt + sigma * Math.Sqrt(dt) * normals[i]);
                sum += VarianceSwapMath.RealisedVariance(spots, steps, steps, strike, cap: 0);
            }

            // For a normal return with mean m and variance v, Var(R²) = 2v² + 4m²v.
            // One year with AF = steps, no demeaning. The replicated strike has its own
            // absolute 3e-7 quadrature allowance for a 0.001 log step and 7.5-sigma wings.
            double mean = sum / paths;
            double bias = drift * drift * dt;
            double se = Math.Sqrt((2 * variance * variance + 4 * bias * variance) / (steps * paths));
            _output.WriteLine($"Mean {mean:R}, strip {strike:R}, daily bias {bias:R}, SE {se:R}");
            Assert.InRange(Math.Abs(strike - variance), 0, 3e-7);
            Assert.InRange(Math.Abs(mean - variance - bias), 0, 3 * se);
            Assert.InRange(Math.Abs(mean - strike), 0, 3 * se + bias + 3e-7);
        }

        [Fact]
        public void CoarserMonitoringMissesARoundTripAndTheCapLimitsTheFinePayoff()
        {
            const double strike = 0.04;
            double fine = VarianceSwapMath.RealisedVariance(new double[] { 100, 130, 100 }, 2, 2, strike, 0);
            double coarse = VarianceSwapMath.RealisedVariance(new double[] { 100, 100 }, 1, 1, strike, 0);
            double capped = VarianceSwapMath.RealisedVariance(new double[] { 100, 130, 100 }, 2, 2, strike, 1.5);
            Assert.Equal(0, coarse);
            Assert.Equal(2 * Math.Pow(Math.Log(1.3), 2), fine, 14);
            Assert.Equal(0.09, capped, 14);
        }
    }
}
