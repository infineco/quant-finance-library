using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using InFine.QuantFinance.Backtesting;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Benchmarks
{
    /// <summary>Deterministic FP64 workloads shared by CPU and CUDA. Construction is outside timing.</summary>
    public sealed class Lot2Data
    {
        public string Name;
        public object Kernel;
        public string Entry;
        public object[] Arguments;
        public Array[] Inputs, Outputs;
        public Action<int> Cpu;
        public Func<int> NonConverged;
        public double Tolerance;

        public static string Checksum(params Array[] arrays)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            foreach (var a in arrays)
            {
                writer.Write(a is double[]? "double" : "int");
                writer.Write(a.Length);
                foreach (var value in a)
                    if (value is double d) writer.Write(d); else writer.Write((int)value);
            }
            return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
        }

        /// <summary>Reject nonfinite values and errors above an absolute tolerance, returning the maximum error.</summary>
        public static double Error(double[] expected, double[] actual, double tolerance)
        {
            if (expected.Length != actual.Length) throw new InvalidOperationException("Length mismatch");
            double max = 0;
            for (int i = 0; i < expected.Length; ++i)
            {
                if (!double.IsFinite(expected[i]) || !double.IsFinite(actual[i])) throw new InvalidOperationException("Nonfinite output");
                max = Math.Max(max, Math.Abs(expected[i] - actual[i]));
            }
            if (max > tolerance) throw new InvalidOperationException($"Agreement failed: {max:R} > {tolerance:R}");
            return max;
        }

        private static void For(int n, int workers, Action<int> action)
        {
            if (workers == 1) { for (int i = 0; i < n; ++i) action(i); }
            else Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = workers }, action);
        }

        public static Lot2Data Hedge(int n)
        {
            const int steps = 252;
            var draws = HedgePaths.LogReturns(n, steps, 1, 0.05, 0.01, 0.2, 41);
            var spots = HedgePaths.Spots(100, draws, n, steps);
            var pnl = new double[n]; var fees = new double[n];
            double premium = BlackScholesKernels.Price(1, 100, 100, 1, 0.03, 0.01, 0.2);
            return new Lot2Data
            {
                Name = "hedge",
                Kernel = new DeltaHedgeKernels(),
                Entry = "SimulatePaths",
                Tolerance = 1e-8,
                Inputs = new Array[] { draws, spots },
                Outputs = new Array[] { pnl, fees },
                NonConverged = () => 0,
                Arguments = new object[] { n, steps, spots, 1, 100.0, 100.0, 1.0, 0.03, 0.01, 0.2, 0.001, premium, pnl, fees },
                Cpu = workers => For(n, workers, i => DeltaHedgeKernels.EvaluatePath(i, n, steps, spots, 1, 100, 100, 1, 0.03, 0.01, 0.2, 0.001, premium, pnl, fees))
            };
        }

        public static Lot2Data Merton(int n)
        {
            var sign = new int[n];
            var s = new double[n]; var k = new double[n]; var t = new double[n];
            var r = new double[n]; var q = new double[n]; var vol = new double[n];
            var price = new double[n]; var terms = new int[n]; var tail = new double[n];
            for (int i = 0; i < n; ++i)
            {
                sign[i] = i % 2 == 0 ? 1 : -1; s[i] = 90 + i % 21; k[i] = 70 + i % 61;
                t[i] = 0.1 + (i % 30) * 0.1; r[i] = -0.01 + (i % 5) * 0.01;
                q[i] = (i % 3) * 0.005; vol[i] = 0.1 + (i % 9) * 0.05;
            }
            return new Lot2Data
            {
                Name = "merton",
                Kernel = new MertonJumpKernels(),
                Entry = "PriceArray",
                Tolerance = 1e-9,
                Inputs = new Array[] { sign, s, k, t, r, q, vol },
                Outputs = new Array[] { price, tail, terms },
                NonConverged = () => tail.Count(x => !double.IsFinite(x) || x > 1e-12),
                Arguments = new object[] { n, price, terms, tail, sign, s, k, t, r, q, vol, 2.0, -0.1, 0.2, 1e-12, 1000 },
                Cpu = workers => For(n, workers, i => price[i] = MertonJumpKernels.Price(sign[i], s[i], k[i], t[i], r[i], q[i], vol[i], 2, -0.1, 0.2, 1e-12, 1000, out terms[i], out tail[i]))
            };
        }

        public static Lot2Data Sabr(int n)
        {
            var smiles = new SabrSmile[n];
            for (int i = 0; i < n; ++i)
            {
                double f = 0.03, t = 0.5 + (i % 10) * 0.25;
                var truth = new SabrParameters(0.04 + (i % 5) * 0.005, 0.5, -0.3 + (i % 7) * 0.1, 0.4 + (i % 4) * 0.1);
                var strikes = Enumerable.Range(-4, 9).Select(j => f + j * 0.003).ToArray();
                smiles[i] = new SabrSmile(f, t, strikes, strikes.Select(k => truth.Quote(f, k, t, VolatilityQuoteType.Lognormal)).ToArray(), new SabrParameters(0.035, 0.5, 0, 0.3));
            }
            var b = new SabrBatch(smiles, 1e-10, 100);
            return new Lot2Data
            {
                Name = "sabr",
                Kernel = new SabrKernels(),
                Entry = "FitArray",
                Tolerance = 1e-7,
                Inputs = new Array[] { b.Offsets, b.Inputs, b.Points, b.Validation },
                Outputs = new Array[] { b.Output, b.Residuals, b.Status },
                NonConverged = () => b.Status.Count(s => s != (int)SabrStatus.Converged),
                Cpu = b.RunOnHost,
                Arguments = new object[] { n, b.Tolerance, b.MaxIterations, b.Offsets, b.Inputs, b.Points, b.Validation, b.Output, b.Residuals, b.Status, b.Iterations }
            };
        }
    }
}
