using System;
using System.Diagnostics;
using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// Calls the static <c>[EntryPoint]</c> of <see cref="FdBlackScholesBatchKernels"/> on the host (where <c>threadIdx = 0</c>
    /// and <c>blockDim = gridDim = 1</c>, so its grid-stride loop covers the whole batch), with the signature of the
    /// <c>HybRunner</c> wrapper. Public because <see cref="FdBlackScholesBatch.RunOnDevice"/> binds to it dynamically.
    /// </summary>
    public sealed class EntryPointOnHost
    {
        public void Price(int optionCount,
            int[] sign, double[] spot, double[] strike, double[] maturity, double[] volatility, double[] rate,
            double[] dividendYield, int[] american,
            int timeSteps, int dampingSteps, double theta, int nodeCount,
            double[] x, double[] s, double[] dplus, double[] dminus,
            double[] lowerExplicit, double[] diagonalExplicit, double[] upperExplicit,
            double[] lowerImplicit, double[] diagonalImplicit, double[] upperImplicit,
            double[] values, double[] rhs, double[] scratch, double[] exercise,
            double[] price, double[] delta, double[] gamma, int[] status)
        {
            FdBlackScholesBatchKernels.Price(optionCount, sign, spot, strike, maturity, volatility, rate, dividendYield, american,
                timeSteps, dampingSteps, theta, nodeCount, x, s, dplus, dminus,
                lowerExplicit, diagonalExplicit, upperExplicit, lowerImplicit, diagonalImplicit, upperImplicit,
                values, rhs, scratch, exercise, price, delta, gamma, status);
        }
    }

    /// <summary>
    /// The batched PDE kernel through the Hybridizer entry point <see cref="FdBlackScholesBatchKernels.Price"/>: on the host
    /// (needs the Hybridizer runtime to load, so x64 but no GPU) and through HybRunner on a CUDA device, each compared with
    /// <see cref="FdBlackScholesBatch.RunOnHost"/>, whose agreement with <see cref="FdBlackScholesVanillaEngine"/> and the
    /// closed form is tested in <see cref="FdBlackScholesBatchTests"/>. Kept in its own class so that no other test
    /// JIT-compiles a method touching Hybridizer types (they do not load on arm64).
    /// </summary>
    public class FdBlackScholesBatchCudaTests
    {
        private const string Binary = NativeEnvironment.CudaSatelliteName;
        private const int Count = 3001;   // not a multiple of the launch, so the grid-stride tail is exercised

        private readonly ITestOutputHelper _output;

        public FdBlackScholesBatchCudaTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [HybridizerFact]
        public void EntryPointRunOnTheHostMatchesRunOnHost()
        {
            // Same kernel core, interleaved layout (option j at offset j, stride count) against contiguous buffers: only the
            // indexing differs, so the results are bit-identical.
            var book = new BatchBook(100, 211);
            var host = book.CreateBatch();
            host.RunOnHost();
            var entry = book.CreateBatch();
            entry.RunOnDevice(new EntryPointOnHost());
            Assert.Equal(host.Price, entry.Price);
            Assert.Equal(host.Delta, entry.Delta);
            Assert.Equal(host.Gamma, entry.Gamma);
            Assert.All(entry.Status, status => Assert.Equal(0, status));
        }

        private static dynamic Wrap(int gridDim, int blockDim)
        {
            // HybRunner resolves a bare file name against the current directory, not the test assembly's folder.
            HybRunner runner = HybRunner.Cuda(NativeEnvironment.CudaSatellitePath).SetDistrib(gridDim, blockDim);
            return runner.Wrap(new FdBlackScholesBatchKernels());
        }

        private static void AssertSameAsHost(FdBlackScholesBatch host, FdBlackScholesBatch device, string what, ITestOutputHelper output)
        {
            // Both sides run the same arithmetic on the same grids; the device differs by fused multiply-adds and its own
            // log (one call per option, for the read at the spot). The 100 steps of the Thomas recursion and the cubic read
            // amplify the 1e-16 relative differences by a factor of the order of 100 at most (the host run differs from the
            // engine, which reassembles the operator, by 6e-14 on prices of 80): 1e-10 absolute on prices of up to ~100 keeps
            // a margin of 1000. Delta and gamma are slope and curvature of the cubic, 1e-9.
            double worstPrice = 0.0, worstDelta = 0.0, worstGamma = 0.0;
            for (var j = 0; j < host.OptionCount; j++)
            {
                Assert.True(device.Status[j] == 0, $"{what}: option {j}: status {device.Status[j]}");
                worstPrice = Math.Max(worstPrice, Math.Abs(device.Price[j] - host.Price[j]));
                worstDelta = Math.Max(worstDelta, Math.Abs(device.Delta[j] - host.Delta[j]));
                worstGamma = Math.Max(worstGamma, Math.Abs(device.Gamma[j] - host.Gamma[j]));
                Assert.True(Math.Abs(device.Price[j] - host.Price[j]) <= 1e-10, $"{what}: option {j}: device {device.Price[j]:R}, host {host.Price[j]:R}");
                Assert.True(Math.Abs(device.Delta[j] - host.Delta[j]) <= 1e-9, $"{what}: option {j} delta: device {device.Delta[j]:R}, host {host.Delta[j]:R}");
                Assert.True(Math.Abs(device.Gamma[j] - host.Gamma[j]) <= 1e-9, $"{what}: option {j} gamma: device {device.Gamma[j]:R}, host {host.Gamma[j]:R}");
            }
            output.WriteLine($"{what}: max |device - host| price {worstPrice:E2}, delta {worstDelta:E2}, gamma {worstGamma:E2} over {host.OptionCount} options");
        }

        [GpuFact(Binary)]
        public void DeviceMatchesTheHostForAFewThousandOptions()
        {
            var book = new BatchBook(7, Count);
            var host = book.CreateBatch();
            var stopwatch = Stopwatch.StartNew();
            host.RunOnHost(0);
            var hostParallel = stopwatch.Elapsed.TotalSeconds;

            // 4 blocks of 64 threads = 256 threads for 3001 options: every thread loops over about twelve options.
            var small = book.CreateBatch();
            small.RunOnDevice(Wrap(4, 64));
            AssertSameAsHost(host, small, "grid-stride launch (256 threads)", _output);

            // One option per thread, the intended launch; the first call above has compiled and loaded the module, so this is
            // the time of the launch plus the copy of the arrays to the device and back (HybRunner copies every array).
            const int blockDim = 128;
            var device = book.CreateBatch();
            var runner = Wrap((Count + blockDim - 1) / blockDim, blockDim);
            stopwatch.Restart();
            device.RunOnDevice(runner);
            var deviceSeconds = stopwatch.Elapsed.TotalSeconds;
            AssertSameAsHost(host, device, "one option per thread", _output);

            // Throughput of one host thread, on the first 200 options only (the book is homogeneous in cost).
            var sample = new BatchBook(7, 200).CreateBatch();
            stopwatch.Restart();
            sample.RunOnHost(1);
            var hostSingle = stopwatch.Elapsed.TotalSeconds * Count / 200;

            _output.WriteLine($"{Count} options, {device.NodeCount} nodes x {device.TimeSteps} steps (european and american):");
            _output.WriteLine($"  GPU (kernel + transfers) {deviceSeconds * 1e3:F1} ms = {Count / deviceSeconds:F0} options/s");
            _output.WriteLine($"  CPU all cores            {hostParallel * 1e3:F1} ms = {Count / hostParallel:F0} options/s (includes JIT warm-up)");
            _output.WriteLine($"  CPU one thread           {hostSingle * 1e3:F1} ms = {Count / hostSingle:F0} options/s (extrapolated from 200 options)");
        }

        [GpuFact(Binary)]
        public void DeviceEuropeansMatchTheClosedForm()
        {
            // The device against an independent implementation, not only against the host run of the same code: the
            // tolerance and the grid are those of FdBlackScholesBatchTests.EuropeansMatchTheBlackScholesClosedForm.
            var book = new BatchBook(10, 150, allowAmerican: false);
            var batch = book.CreateBatch(new PdeOptions { TimeSteps = 400, SpaceNodes = 400 });
            batch.RunOnDevice(Wrap(2, 128));
            for (var j = 0; j < book.Count; j++)
            {
                var expected = InFine.QuantFinance.ClosedForm.BlackScholes.Price(book.Type[j], book.Spot[j], book.Strike[j],
                    book.Maturity[j], book.Rate[j], book.DividendYield[j], book.Volatility[j]);
                var tolerance = 1e-4 + 1e-4 * expected;
                Assert.True(Math.Abs(batch.Price[j] - expected) <= tolerance, $"option {j}: device {batch.Price[j]:R}, closed form {expected:R}");
            }
        }
    }
}
