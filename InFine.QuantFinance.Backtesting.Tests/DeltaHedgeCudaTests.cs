using System;
using System.IO;
using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.TestSupport;
using Xunit;

namespace InFine.QuantFinance.Backtesting.Tests
{
    public class DeltaHedgeCudaTests
    {
        [GpuFact(NativeEnvironment.CudaSatelliteName)]
        public void DeviceMatchesFundedPutHedgesPathByPath()
        {
            const int paths = 8195, steps = 63;
            double[] daily = HedgePaths.LogReturns(paths, 252, 1, 0.02, 0.01, 0.25, 38);
            double[] panel = HedgePaths.Spots(100, daily, paths, steps);
            var hedge = new DeltaHedge(OptionType.Put, 100, 105, 1, 0.02, 0.01, 0.2, 0.0005);
            HedgeResult cpu = hedge.Simulate(panel, paths);
            var pnl = new double[paths];
            var fees = new double[paths];
            HybRunner runner = HybRunner.Cuda(Path.Combine(AppContext.BaseDirectory, NativeEnvironment.CudaSatelliteName))
                .SetDistrib(32, 128);
            dynamic kernels = runner.Wrap(new DeltaHedgeKernels());
            kernels.SimulatePaths(paths, steps, panel, -1, 100.0, 105.0, 1.0, 0.02, 0.01, 0.2, 0.0005,
                hedge.Premium, pnl, fees);
            Assert.Equal(cudaError_t.cudaSuccess, cuda.DeviceSynchronize());

            // Absolute bounds allow device math and FMA rounding across 63 trades even for near-zero P&L.
            // Fee rounding is smaller because each trade is scaled by 5 bp.
            for (int p = 0; p < paths; ++p)
            {
                Assert.InRange(Math.Abs(pnl[p] - cpu.Pnl[p]), 0, 1e-10);
                Assert.InRange(Math.Abs(fees[p] - cpu.Fees[p]), 0, 1e-12);
            }
        }
    }
}
