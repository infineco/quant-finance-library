using System;
using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    public class MertonJumpBatchTests
    {
        private const int Count = 1027; // Exercise the grid-stride remainder after two full passes.
        private const double Tolerance = MertonJumpDiffusion.DefaultTolerance;
        private const int Budget = MertonJumpDiffusion.DefaultMaxTerms;
        private static readonly MertonJumpParameters High = new(1000, 0.003, 0.012);
        private readonly ITestOutputHelper _output;
        private readonly int[] _sign = new int[Count];
        private readonly OptionType[] _type = new OptionType[Count];
        private readonly double[] _spot = new double[Count], _strike = new double[Count], _time = new double[Count],
            _rate = new double[Count], _yield = new double[Count], _sigma = new double[Count];

        public MertonJumpBatchTests(ITestOutputHelper output)
        {
            _output = output;
            double[] times = { 0, 1e-6, 1.0 / 365, 0.25, 1, 2, 3 };
            for (int i = 0; i < Count; ++i)
            {
                _sign[i] = i % 2 == 0 ? 1 : -1;
                _type[i] = (OptionType)_sign[i];
                _spot[i] = 90 + i % 21;
                _strike[i] = 70 + i % 61;
                _time[i] = times[i % times.Length];
                _rate[i] = -0.01 + 0.01 * (i % 5);
                _yield[i] = 0.005 * (i % 3);
                _sigma[i] = 0.05 * (i % 9);
            }
        }

        [Fact]
        public void ManagedBatchMatchesScalarIncludingBudgetExhaustion()
        {
            foreach (int cap in new[] { 2, Budget })
            {
                var batch = MertonJumpDiffusion.Price(_type, _spot, _strike, _time, _rate, _yield, _sigma,
                    High, Tolerance, cap);
                for (int i = 0; i < Count; ++i)
                {
                    Assert.Equal(MertonJumpDiffusion.Price(_type[i], _spot[i], _strike[i], _time[i],
                        _rate[i], _yield[i], _sigma[i], High, Tolerance, cap), batch[i]);
                    Assert.Equal(cap == Budget || _time[i] == 0, batch[i].Converged);
                }
            }
        }

        [HybridizerFact]
        public void GridStrideOnHostMatchesManagedBatch()
        {
            double[] prices = new double[Count], bounds = new double[Count];
            int[] terms = new int[Count];
            MertonJumpKernels.PriceArray(Count, prices, terms, bounds, _sign, _spot, _strike, _time, _rate,
                _yield, _sigma, High.Intensity, High.LogMean, High.LogVolatility, Tolerance, Budget);
            var expected = MertonJumpDiffusion.Price(_type, _spot, _strike, _time, _rate, _yield, _sigma, High);
            for (int i = 0; i < Count; ++i)
                Assert.Equal(expected[i], new MertonPrice(prices[i], terms[i], bounds[i], bounds[i] <= Tolerance));
        }

        [GpuFact(NativeEnvironment.CudaSatelliteName)]
        public void CudaPricesAndConvergenceMatchManagedBatch()
        {
            dynamic gpu = HybRunner.Cuda(NativeEnvironment.CudaSatellitePath).SetDistrib(4, 128)
                .Wrap(new MertonJumpKernels());
            foreach (var jumps in new[] { new MertonJumpParameters(1.7, -0.14, 0.28), High })
            {
                var expected = MertonJumpDiffusion.Price(_type, _spot, _strike, _time, _rate, _yield, _sigma, jumps);
                double[] prices = new double[Count], bounds = new double[Count];
                int[] terms = new int[Count];
                gpu.PriceArray(Count, prices, terms, bounds, _sign, _spot, _strike, _time, _rate, _yield, _sigma,
                    jumps.Intensity, jumps.LogMean, jumps.LogVolatility, Tolerance, Budget);
                double worst = 0;
                for (int i = 0; i < Count; ++i)
                {
                    Assert.True(expected[i].Converged);
                    Assert.InRange(bounds[i], 0, Tolerance);
                    Assert.InRange(terms[i], 1, Budget);
                    // Absolute floor scaled by spot: allow different libm/FMA rounding in
                    // two sums of up to a thousand terms, including near-zero premiums.
                    double error = Math.Abs(prices[i] - expected[i].Price);
                    Assert.True(error <= 2e-12 * _spot[i], $"Row {i}: GPU {prices[i]:R}, CPU {expected[i].Price:R}");
                    worst = Math.Max(worst, error);
                }
                _output.WriteLine($"Intensity {jumps.Intensity}, {Count} rows, max absolute error {worst:E4}");
            }
        }
    }
}
