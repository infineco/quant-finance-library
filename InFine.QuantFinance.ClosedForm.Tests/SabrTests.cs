using System;
using System.Linq;
using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    public class SabrTests
    {
        private readonly ITestOutputHelper _output;
        public SabrTests(ITestOutputHelper output) => _output = output;

        // The first three cases in tools/QuantLibParity/parity/areas/sabr.py. Regenerate with
        // run.py --area sabr and read out/sabr/inputs.json (mpmath integral and QuantLib 1.44).
        private static readonly SabrParameters[] Truth =
        {
            new(0.009, 0, -0.35, 0.55), new(0.04, 0.5, 0.25, 0.6), new(0.09, 0.75, -0.4, 0.4)
        };

        private static SabrSmile Reference(int i)
        {
            double[][] vols =
            {
                new[] { 0.01153831579538237, 0.010719466271590986, 0.009973601444666778, 0.009370373437500001,
                    0.009003220721112514, 0.008937679111789582, 0.009152475177837526 },
                new[] { 0.3299166678869388, 0.2786927336896961, 0.2513838374762855, 0.24575407615036451,
                    0.25386046440014876, 0.26709253632571617, 0.2811839169004224 },
                new[] { 0.3142332247968666, 0.27140247969649434, 0.24005736385172124, 0.21788250565629078,
                    0.20395813642188657, 0.19711399186626813, 0.19544249996276739 }
            };
            double f = i == 1 ? 0.03 : -0.005;
            var strikes = Enumerable.Range(-3, 7).Select(j => f + j * 0.005).ToArray();
            var quotes = vols[i].Select(v => i == 0 ? VolatilityQuote.Normal(v)
                : i == 1 ? VolatilityQuote.Lognormal(v) : VolatilityQuote.ShiftedLognormal(v, 0.035)).ToArray();
            return new SabrSmile(f, 2, strikes, quotes, new SabrParameters(0.8 * Truth[i].Alpha, Truth[i].Beta, 0, 0.3));
        }

        [Fact]
        public void IndependentQuotes_RepriceWithinAbsoluteVolatilityAndPriceBudgets()
        {
            for (int i = 0; i < Truth.Length; ++i)
            {
                var smile = Reference(i);
                var result = SabrBatch.Fit(smile, 1e-12);
                Assert.Equal(SabrStatus.Converged, result.Status);
                Assert.InRange(result.Iterations, 1, 100);
                Assert.InRange(result.Rms, 0, 1e-12);
                var fit = result.Parameters.Value;
                Assert.Equal(Truth[i].Beta, fit.Beta);
                // These well-spaced seven-strike slices identify even the weaker rho and nu columns.
                Assert.InRange(Math.Abs(Truth[i].Alpha - fit.Alpha), 0, 1e-8);
                Assert.InRange(Math.Abs(Truth[i].Rho - fit.Rho), 0, 1e-8);
                Assert.InRange(Math.Abs(Truth[i].Nu - fit.Nu), 0, 1e-8);
                for (int j = 0; j < smile.Strikes.Length; ++j)
                {
                    var quote = smile.Quotes[j];
                    double k = smile.Strikes[j], f = smile.Forward, t = smile.Expiry;
                    var model = Truth[i].Quote(f, k, t, quote.Type, quote.Shift);
                    // Roundoff in elementary functions. RMS <= 1e-12 bounds each error by sqrt(7)e-12.
                    Assert.InRange(Math.Abs(model.Volatility - quote.Volatility), 0, 1e-14);
                    var repriced = fit.Quote(f, k, t, quote.Type, quote.Shift);
                    Assert.InRange(Math.Abs(repriced.Volatility - quote.Volatility), 0, 3e-12);
                    Assert.InRange(Math.Abs(repriced.Volatility - quote.Volatility - result.Residuals[j]), 0, 1e-15);
                    // Unit notional, undiscounted. Vega < 1 for both conventions at these inputs.
                    Assert.InRange(Math.Abs(repriced.UndiscountedPrice(1, f, k, t)
                        - quote.UndiscountedPrice(1, f, k, t)), 0, 3e-12);
                }
            }
        }

        [Fact]
        public void AtmIsContinuousAndZeroVolOfVolHasTheConstantLevelLimitForNormalAndBetaOneBlack()
        {
            for (int i = 0; i < Truth.Length; ++i)
            {
                var smile = Reference(i);
                var q = smile.Quotes[0];
                double f = smile.Forward;
                double Vol(SabrParameters p, double k) => p.Quote(f, k, 2, q.Type, q.Shift).Volatility;
                foreach (double sign in new[] { -1, 1 })
                {
                    // Includes the slope over 1e-12 of absolute strike (Black scales with 1/F).
                    Assert.InRange(Math.Abs(Vol(Truth[i], f + sign * 1e-12) - Vol(Truth[i], f)), 0, 2e-11);
                    var zero = Truth[i] with { Beta = i == 0 ? 0 : 1, Nu = 0 };
                    double k = f + sign * 0.01;
                    Assert.Equal(zero.Alpha, Vol(zero, k));
                    Assert.InRange(Math.Abs(Vol(zero with { Nu = 1e-12 }, k) - zero.Alpha), 0, 1e-12);
                }
            }
        }

        private static SabrSmile[] Mixed()
        {
            var normal = Reference(0);
            var shifted = Reference(2);
            var invalid = Reference(2);
            invalid.Strikes[0] = -0.035;
            var shortSlice = normal with { Quotes = normal.Quotes[..2], Strikes = normal.Strikes[..2] };
            var black = Reference(1);
            var failure = normal with { Initial = new SabrParameters(0.01, 0, 0.98, 10) };
            return new[] { normal, invalid, black, shortSlice, failure, shifted,
                black with { Quotes = black.Quotes[1..], Strikes = black.Strikes[1..] } };
        }

        [Fact]
        public void FailedSlicesAreLocalAndRerunsStartFromTheSameInputs()
        {
            var smiles = Mixed();
            var batch = new SabrBatch(smiles);
            Assert.Throws<InvalidOperationException>(() => batch.Result(0));
            foreach (int workers in new[] { 1, 2 })
            {
                batch.RunOnHost(workers);
                Assert.Equal(SabrStatus.InvalidInput, batch.Result(1).Status);
                Assert.Equal(SabrStatus.Underdetermined, batch.Result(3).Status);
                Assert.Equal(SabrStatus.NumericalFailure, batch.Result(4).Status);
                foreach (int i in new[] { 0, 2, 5, 6 }) Assert.Equal(SabrStatus.Converged, batch.Result(i).Status);
                for (int i = 0; i < smiles.Length; ++i)
                {
                    var single = SabrBatch.Fit(smiles[i]);
                    var actual = batch.Result(i);
                    Assert.Equal(single.Status, actual.Status);
                    Assert.Equal(single.Iterations, actual.Iterations);
                    Assert.Equal(single.Parameters, actual.Parameters);
                    Assert.Equal(single.Residuals, actual.Residuals);
                    Assert.Equal(single.Rms, actual.Rms);
                }
            }
        }

        [Fact]
        public void ValidateConventionsParametersAndTermination()
        {
            var s = Reference(2);
            var p = s.Initial;
            Assert.Throws<ArgumentException>(() => p.Quote(-0.005, -0.04, 2, VolatilityQuoteType.ShiftedLognormal, 0.035));
            Assert.Equal(SabrStatus.InvalidInput, SabrBatch.Fit(s with { Forward = -0.035 }).Status);
            Assert.Equal(SabrStatus.InvalidInput, SabrBatch.Fit(s with { Quotes = s.Quotes[..5] }).Status);
            Assert.Equal(SabrStatus.InvalidInput, SabrBatch.Fit(Reference(0) with { Initial = p }).Status);
            foreach (var bad in new[] { p with { Alpha = 0 }, p with { Rho = -1 }, p with { Nu = -1 }, p with { Beta = 1.1 } })
                Assert.Equal(SabrStatus.InvalidInput, SabrBatch.Fit(s with { Initial = bad }).Status);
            Assert.Equal(SabrStatus.Underdetermined, SabrBatch.Fit(s with { Strikes = new double[7] }).Status);
            var limited = SabrBatch.Fit(s, maxIterations: 1);
            Assert.Equal(SabrStatus.IterationLimit, limited.Status);
            Assert.Equal(1, limited.Iterations);
            Assert.True(limited.Rms > 1e-10);
            Assert.Equal(7, limited.Residuals.Length);
            Assert.Equal(0, SabrBatch.Fit(s with { Initial = Truth[2] }).Iterations);
            s.Quotes[2] = VolatilityQuote.ShiftedLognormal(0.2, 0.04);
            Assert.Equal(SabrStatus.InvalidInput, SabrBatch.Fit(s).Status);
            s.Quotes[2] = VolatilityQuote.Normal(0.01);
            Assert.Equal(SabrStatus.InvalidInput, SabrBatch.Fit(s).Status);
        }

        [GpuFact(NativeEnvironment.CudaSatelliteName)]
        public void CudaFitsMatchCpuIncludingFailuresAndGridStrideTail()
        {
            var cases = Mixed();
            var smiles = Enumerable.Range(0, 517).Select(i => cases[i % cases.Length]).ToArray();
            var runner = HybRunner.Cuda(NativeEnvironment.CudaSatellitePath).SetDistrib(4, 64);
            var wrapped = runner.Wrap(new SabrKernels());
            foreach (int limit in new[] { 100, 1 })
            {
                var host = new SabrBatch(smiles, 1e-10, limit);
                var device = new SabrBatch(smiles, 1e-10, limit);
                host.RunOnHost();
                device.RunOnDevice(wrapped);
                Assert.Equal(cudaError_t.cudaSuccess, cuda.DeviceSynchronize());
                double maxResidual = 0, maxRms = 0, maxParameter = 0;
                int maxSteps = 0;
                for (int i = 0; i < smiles.Length; ++i)
                {
                    var a = host.Result(i);
                    var b = device.Result(i);
                    Assert.Equal(a.Status, b.Status);
                    Assert.Equal(a.Residuals.Length, b.Residuals.Length);
                    maxSteps = Math.Max(maxSteps, Math.Abs(a.Iterations - b.Iterations));
                    if (!a.Parameters.HasValue) continue;
                    maxRms = Math.Max(maxRms, Math.Abs(a.Rms - b.Rms));
                    for (int j = 0; j < a.Residuals.Length; ++j)
                        maxResidual = Math.Max(maxResidual, Math.Abs(a.Residuals[j] - b.Residuals[j]));
                    for (int j = 0; j < 3; ++j)
                        maxParameter = Math.Max(maxParameter, Math.Abs(host.Output[4 * i + j] - device.Output[4 * i + j]));
                }
                _output.WriteLine($"SABR FP64 count={smiles.Length} limit={limit} max absolute differences " +
                    $"residual={maxResidual:R} RMS={maxRms:R} parameter={maxParameter:R} iterations={maxSteps}");
                // Allow a threshold crossing one step earlier and amplified roundoff in the finite differences.
                Assert.InRange(maxSteps, 0, 1);
                Assert.InRange(maxRms, 0, 1e-9);
                Assert.InRange(maxResidual, 0, 1e-9);
                Assert.InRange(maxParameter, 0, 1e-7);
            }
        }
    }
}
