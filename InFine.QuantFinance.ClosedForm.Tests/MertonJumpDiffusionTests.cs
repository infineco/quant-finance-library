using System;
using System.Numerics;
using Xunit;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    public class MertonJumpDiffusionTests
    {
        private static readonly MertonJumpParameters Jumps = new(1.7, -0.14, 0.28);

        // Absolute price error: the two discounted legs are O(100), even for a near-zero premium.
        // 5e-11 covers both probability tails at 1e-13 plus floating-point summation.
        private static void Close(double expected, double actual, double tolerance = 5e-11)
        {
            Assert.True(Math.Abs(expected - actual) <= tolerance,
                $"Expected {expected:R}, got {actual:R}, absolute tolerance {tolerance:R}");
        }

        [Fact]
        public void ZeroIntensityAndDegenerateCasesReduceToBlackScholes()
        {
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
                foreach (var (spot, strike, t, jumps) in new[] {
                    (100, 95, 1, Jumps with { Intensity = 0 }), (100, 95, 1, new MertonJumpParameters(1000, 0, 0)),
                    (100, 95, 0, Jumps), (100, 0, 1, Jumps), (0, 95, 1, Jumps) })
                {
                    var p = MertonJumpDiffusion.Price(type, spot, strike, t, -0.01, 0.02, 0.21, jumps);
                    Assert.Equal(BlackScholes.Price(type, spot, strike, t, -0.01, 0.02, 0.21), p.Price);
                    Assert.True(p.Converged);
                    Assert.Equal(0.0, p.TailBound);
                }
        }

        [Fact]
        public void CompensatedForwardParityAndBounds()
        {
            foreach (var jumps in new[] { Jumps, new MertonJumpParameters(1200, 0.015, 0.01),
                new MertonJumpParameters(950, 1, 0.2), new MertonJumpParameters(2, -0.25, 0) })
                foreach (double t in new[] { 1e-6, 0.5, 2 })
                {
                    const double r = -0.01, q = 0.025;
                    double prepaid = 100 * Math.Exp(-q * t);
                    double multiplier = Math.Exp(jumps.LogMean + Math.Pow(jumps.LogVolatility, 2) / 2);
                    // Compound Poisson generating function evaluated at E[exp(Y)].
                    double carry = r - q - jumps.Compensator + jumps.Intensity * (multiplier - 1);
                    Close(100 * Math.Exp((r - q) * t), 100 * Math.Exp(carry * t), 2e-10);
                    foreach (double k in new[] { 60.0, 100, 175 })
                    {
                        double cash = k * Math.Exp(-r * t);
                        var call = MertonJumpDiffusion.Price(OptionType.Call, 100, k, t, r, q, 0, jumps);
                        var put = MertonJumpDiffusion.Price(OptionType.Put, 100, k, t, r, q, 0, jumps);
                        Assert.True(call.Converged && put.Converged);
                        Assert.InRange(call.Price, Math.Max(0, prepaid - cash), prepaid);
                        Assert.InRange(put.Price, Math.Max(0, cash - prepaid), cash);
                        Close(prepaid - cash, call.Price - put.Price);
                    }
                }
        }

        [Fact]
        public void PureDoublingJumpsLeaveOnlyTheNoJumpPutPayoff()
        {
            // At least one doubling puts the asset above 100. With zero jumps the compensated
            // asset is 100 exp(-0.4) and the probability of this event is exp(-0.4).
            var jumps = new MertonJumpParameters(0.4, Math.Log(2), 0);
            var put = MertonJumpDiffusion.Price(OptionType.Put, 100, 100, 1, 0, 0, 0, jumps);
            Close(100 * (1 - Math.Exp(-0.4)) * Math.Exp(-0.4), put.Price);
        }

        // Fourier inversion of min(S_T,K) via exp(-|log(S_T/K)|/2). Evaluate the compound
        // Poisson characteristic exponent directly, without conditioning on a jump count.
        private static double DiscountedMinimum(double k, double t, MertonJumpParameters jumps, double step)
        {
            const double sigma = 0.2;
            double m = jumps.LogMean, d = jumps.LogVolatility;
            double drift = 0.03 - 0.01 - sigma * sigma / 2 - jumps.Intensity * (Math.Exp(m + d * d / 2) - 1);
            double sum = 0;
            // Composite trapezoid. The diffusion damps the omitted tail by at least exp(-50).
            int intervals = (int)Math.Ceiling(10 / (sigma * Math.Sqrt(t) * step));
            for (int i = 0; i <= intervals; i++)
            {
                double u = i * step;
                var z = new Complex(0.5, u);
                var jump = Complex.Exp(m * z + 0.5 * d * d * z * z);
                var exponent = z * (Math.Log(100 / k) + drift * t)
                    + t * (0.5 * sigma * sigma * z * z + jumps.Intensity * (jump - 1));
                double weight = i == 0 || i == intervals ? 0.5 : 1;
                sum += weight * Complex.Exp(exponent).Real / (0.25 + u * u);
            }
            return k * Math.Exp(-0.03 * t) * step * sum / Math.PI;
        }

        [Fact]
        public void NonzeroJumpsMatchIndependentFourierQuadrature()
        {
            foreach (var jumps in new[] { Jumps, new MertonJumpParameters(1000, 0.003, 0.012) })
                foreach (double t in new[] { 1.0 / 365, 0.5, 2 })
                    foreach (double k in new[] { 80.0, 100, 125 })
                    {
                        double min = DiscountedMinimum(k, t, jumps, 0.025);
                        // Halve the step to check quadrature error. Allow 2e-10 absolute for
                        // cancellation in the characteristic exponent multiplied by up to 2000.
                        Close(min, DiscountedMinimum(k, t, jumps, 0.05), 2e-10);
                        foreach (var type in new[] { OptionType.Call, OptionType.Put })
                        {
                            double leg = type == OptionType.Call ? 100 * Math.Exp(-0.01 * t) : k * Math.Exp(-0.03 * t);
                            var result = MertonJumpDiffusion.Price(type, 100, k, t, 0.03, 0.01, 0.2, jumps);
                            Assert.True(result.Converged);
                            Close(leg - min, result.Price, 2e-10);
                        }
                    }
        }

        [Fact]
        public void TailBudgetCoversBothMeansEvenWhenZeroCountUnderflows()
        {
            var jumps = new MertonJumpParameters(1000, 0.003, 0.012);
            double reference = 100 * Math.Exp(-0.01) - DiscountedMinimum(100, 1, jumps, 0.025);
            int previous = 0;
            double error = double.PositiveInfinity;
            foreach (double tolerance in new[] { 1e-2, 1e-5, 1e-9, 1e-13 })
            {
                var result = MertonJumpDiffusion.Price(OptionType.Call, 100, 100, 1, 0.03, 0.01, 0.2, jumps, tolerance);
                Assert.True(result.Converged && result.Terms > previous);
                Assert.InRange(result.TailBound, 0, tolerance);
                Close(reference, result.Price, 200 * result.TailBound + 2e-10);
                Assert.True(Math.Abs(reference - result.Price) < error);
                previous = result.Terms;
                error = Math.Abs(reference - result.Price);
            }

            // Nearly all risk-neutral mass is at zero, but the stock-weighted mean is 1000.
            var rare = new MertonJumpParameters(1e-14, Math.Log(1e17), 0);
            var capped = MertonJumpDiffusion.Price(OptionType.Call, 100, 100, 1, 0, 0, 0, rare, maxTerms: 2);
            Assert.False(capped.Converged);
            Assert.Equal(2, capped.Terms);
            Assert.True(capped.TailBound > 0.9);
            var full = MertonJumpDiffusion.Price(OptionType.Call, 100, 100, 1, 0, 0, 0, rare);
            Assert.True(full.Converged);
            Close(100, full.Price);
        }

        [Fact]
        public void RejectsInvalidInputs()
        {
            void Reject(MertonJumpParameters jumps, double tolerance = 1e-12, int cap = 100, double t = 1) =>
                Assert.Throws<ArgumentOutOfRangeException>(() =>
                    MertonJumpDiffusion.Price(OptionType.Call, 100, 100, t, 0, 0, 0.2, jumps, tolerance, cap));
            Reject(Jumps with { Intensity = -1 });
            Reject(Jumps with { Intensity = double.PositiveInfinity });
            Reject(Jumps with { LogMean = double.NaN });
            Reject(Jumps with { LogVolatility = -0.1 });
            Reject(Jumps with { LogVolatility = 100 });
            Reject(Jumps with { Intensity = int.MaxValue, LogMean = 1 });
            Reject(Jumps, 0);
            Reject(Jumps, 1);
            Reject(Jumps, double.NaN);
            Reject(Jumps, cap: 0);
            Reject(Jumps, t: -1);
            Assert.Throws<ArgumentException>(() => MertonJumpDiffusion.Price(new[] { OptionType.Call },
                [], [], [], [], [], [], Jumps));
        }
    }
}
