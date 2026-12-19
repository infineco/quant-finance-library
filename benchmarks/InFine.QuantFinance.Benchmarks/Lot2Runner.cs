using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hybridizer.Runtime.CUDAImports;

namespace InFine.QuantFinance.Benchmarks
{
    /// <summary>Validation-gated, synchronized CPU/CUDA measurements. See docs/lot2-benchmarks.md.</summary>
    public static class Lot2Runner
    {
        private static double Time(Action action)
        {
            var watch = Stopwatch.StartNew(); action(); return watch.Elapsed.TotalMilliseconds;
        }

        private static object Stats(List<double> values)
        {
            var sorted = values.OrderBy(x => x).ToArray();
            double mean = values.Average();
            return new { samplesMs = values, meanMs = mean, medianMs = sorted[sorted.Length / 2], minMs = sorted[0], maxMs = sorted[^1], standardDeviationMs = Math.Sqrt(values.Sum(x => (x - mean) * (x - mean)) / values.Count) };
        }

        private static void Sync()
        {
            var error = cuda.DeviceSynchronize();
            if (error != cudaError_t.cudaSuccess) throw new InvalidOperationException("CUDA synchronization: " + error);
        }

        public static int Run(string output, bool cpuOnly)
        {
            const int warmup = 2, samples = 7;
            int workers = Environment.ProcessorCount;
            var results = new List<object>();
            Directory.CreateDirectory(output);
            foreach (int count in new[] { 64, 65536 })
                foreach (var build in new Func<int, Lot2Data>[] { Lot2Data.Hedge, Lot2Data.Merton, Lot2Data.Sabr })
                {
                    var data = build(count);
                    data.Cpu(1);
                    var reference = data.Outputs.Select(a => (Array)a.Clone()).ToArray();
                    int cpuNonConverged = data.NonConverged();
                    double[] Validate()
                    {
                        var errors = new List<double>();
                        for (int i = 0; i < reference.Length; ++i)
                            if (reference[i] is double[] expected) errors.Add(Lot2Data.Error(expected, (double[])data.Outputs[i], data.Tolerance));
                            else if (!((int[])reference[i]).SequenceEqual((int[])data.Outputs[i])) throw new InvalidOperationException("Status/term mismatch");
                        return errors.ToArray();
                    }
                    data.Cpu(workers); var cpuErrors = Validate();
                    object gpu = null;
                    if (!cpuOnly) gpu = MeasureGpu(data, Validate, warmup, samples);
                    var cpu = new List<object>();
                    foreach (int threads in new[] { 1, workers }.Distinct())
                    {
                        for (int w = 0; w < warmup; ++w) data.Cpu(threads);
                        var times = new List<double>();
                        for (int s = 0; s < samples; ++s) times.Add(Time(() => data.Cpu(threads)));
                        Validate(); cpu.Add(new { threads, timing = Stats(times) });
                    }
                    results.Add(new { workload = data.Name, count, inputChecksum = Lot2Data.Checksum(data.Inputs), cpuNonConverged, cpuMaxAbsoluteErrors = cpuErrors, absoluteTolerance = data.Tolerance, cpu, gpu, cudaUnavailable = cpuOnly ? "Explicit --cpu-only; CUDA not measured" : null });
                    Console.WriteLine($"Validated and measured {data.Name} {count}");
                }
            var report = new { schema = 1, utc = DateTime.UtcNow, commit = Environment.GetEnvironmentVariable("QFL_COMMIT"), os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(), runtime = RuntimeInformation.FrameworkDescription, processorCount = workers, precision = "FP64", configuration = "Release", warmup, samples, results };
            File.WriteAllText(Path.Combine(output, "measurements.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        private static object MeasureGpu(Lot2Data data, Func<double[]> validate, int warmup, int samples)
        {
            string unavailable = GpuScenarios.Probe();
            if (unavailable != null) throw new InvalidOperationException(unavailable);
            cuda.GetDeviceProperties(out cudaDeviceProp prop, 0);
            var runner = HybRunner.Cuda(Path.Combine(AppContext.BaseDirectory, GpuScenarios.Satellite)).SetDistrib(16 * prop.multiProcessorCount, 128);
            runner.Marshaller.cleanUpNativeData = false;
            object wrapped = runner.Wrap(data.Kernel);
            Type[] signature = data.Arguments.Select(a => a is Array ? typeof(IntPtr) : a.GetType()).ToArray();
            MethodInfo method = wrapped.GetType().GetMethod(data.Entry, signature) ?? throw new InvalidOperationException("Missing pointer entry point");
            object[] pointers = null;
            void Upload() { pointers = data.Arguments.Select(a => a is Array ? (object)runner.Marshaller.MarshalManagedToNative(a) : a).ToArray(); Sync(); }
            void Kernel() { int code = (int)method.Invoke(wrapped, pointers); if (code != 0) throw new InvalidOperationException("CUDA launch: " + code); Sync(); }
            void Download() { foreach (var a in data.Outputs) runner.Marshaller.CleanUpManagedData(a); Sync(); }
            void Free() => runner.Marshaller.Free();
            var upload = new List<double>(); var resident = new List<double>(); var download = new List<double>(); var total = new List<double>();
            double[] errors;
            int nonConverged;
            try
            {
                int expectedNonConverged = data.NonConverged();
                // A missing/no-op kernel must not pass by reading the CPU reference back.
                foreach (var a in data.Outputs)
                    if (a is double[] d) Array.Fill(d, double.NaN); else Array.Fill((int[])a, int.MinValue);
                Upload(); Kernel(); Download(); errors = validate(); nonConverged = data.NonConverged();
                if (nonConverged != expectedNonConverged) throw new InvalidOperationException("Convergence mismatch");
                Free();
                for (int w = 0; w < warmup; ++w) { Upload(); Kernel(); Download(); Free(); }
                // Resident launch samples reuse a single allocation and contain no host/device copies.
                Upload();
                for (int s = 0; s < samples; ++s) resident.Add(Time(Kernel));
                Download(); validate(); Free();
                for (int s = 0; s < samples; ++s)
                    total.Add(Time(() => { upload.Add(Time(Upload)); Kernel(); download.Add(Time(Download)); Free(); }));
                validate();
            }
            finally { Free(); }
            return new { device = new string(prop.name).TrimEnd('\0'), blocks = 16 * prop.multiProcessorCount, threadsPerBlock = 128, maxAbsoluteErrors = errors, nonConverged, resident = Stats(resident), uploadIncludingAllocation = Stats(upload), downloadIncludingUnmarshal = Stats(download), totalIncludingAllocationAndFree = Stats(total) };
        }
    }
}
