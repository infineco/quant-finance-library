using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>
    /// Snapshot of independent smiles for repeated fixed-beta least-squares fits. Each run starts from
    /// the original guesses. Use one batch per concurrent run. The exposed kernel buffers support separate
    /// transfer and computation measurements. Treat inputs as read-only. See docs/sabr.md for the layout.
    /// </summary>
    public sealed class SabrBatch
    {
        public int Count => Status.Length;
        public double Tolerance { get; }
        public int MaxIterations { get; }

        /// <summary>Input point offsets, including a final sentinel.</summary>
        public int[] Offsets { get; }
        /// <summary>Input rows of expiry, beta (-1 for normal), alpha, rho, nu.</summary>
        public double[] Inputs { get; }
        /// <summary>Input rows of distance, scale, shape and target volatility.</summary>
        public double[] Points { get; }
        /// <summary>Input preflight status codes, Pending for work to be done.</summary>
        public int[] Validation { get; }
        /// <summary>Output rows of alpha, rho, nu, RMS.</summary>
        public double[] Output { get; }
        /// <summary>Output signed volatility errors, indexed by point.</summary>
        public double[] Residuals { get; }
        /// <summary>Output SabrStatus codes.</summary>
        public int[] Status { get; }
        /// <summary>Output step counts.</summary>
        public int[] Iterations { get; }

        /// <summary>Prepare equally weighted quotes. Tolerance is absolute RMS in each smile's quote units.</summary>
        public SabrBatch(IReadOnlyList<SabrSmile> smiles, double tolerance = 1e-10, int maxIterations = 100)
        {
            ArgumentNullException.ThrowIfNull(smiles);
            if (!(tolerance > 0 && double.IsFinite(tolerance))) throw new ArgumentOutOfRangeException(nameof(tolerance));
            if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations));
            Tolerance = tolerance;
            MaxIterations = maxIterations;
            int n = smiles.Count;
            Offsets = new int[n + 1];
            Inputs = new double[checked(5 * n)];
            Validation = new int[n];
            Output = new double[4 * n];
            Status = new int[n];
            Iterations = new int[n];
            for (int i = 0; i < n; ++i)
                Offsets[i + 1] = checked(Offsets[i] + (smiles[i]?.Strikes?.Length ?? 0));
            // Even a batch of empty slices must have marshalable arrays.
            int size = Math.Max(1, Offsets[n]);
            Points = new double[checked(4 * size)];
            Residuals = new double[size];
            for (int i = 0; i < n; ++i)
                Validation[i] = (int)Prepare(i, smiles[i]);
        }

        private SabrStatus Prepare(int i, SabrSmile smile)
        {
            if (smile?.Strikes == null || smile.Quotes == null || smile.Strikes.Length != smile.Quotes.Length
                || !smile.Initial.Valid || !double.IsFinite(smile.Forward)
                || !(smile.Expiry > 0 && double.IsFinite(smile.Expiry)))
                return SabrStatus.InvalidInput;
            if (smile.Quotes.Length == 0) return SabrStatus.Underdetermined;

            var first = smile.Quotes[0];
            var p = smile.Initial;
            var distinct = new HashSet<double>();
            for (int j = 0; j < smile.Quotes.Length; ++j)
            {
                var quote = smile.Quotes[j];
                int k = 4 * (Offsets[i] + j);
                if (quote.Type != first.Type || quote.Shift != first.Shift
                    || !p.Geometry(smile.Forward, smile.Strikes[j], quote.Type, quote.Shift,
                        out Points[k], out Points[k + 1], out Points[k + 2]))
                    return SabrStatus.InvalidInput;
                Points[k + 3] = quote.Volatility;
                distinct.Add(smile.Strikes[j] + quote.Shift);
            }
            if (distinct.Count < 3) return SabrStatus.Underdetermined;

            Inputs[5 * i] = smile.Expiry;
            Inputs[5 * i + 1] = first.Type == VolatilityQuoteType.Normal ? -1 : p.Beta;
            Inputs[5 * i + 2] = p.Alpha;
            Inputs[5 * i + 3] = p.Rho;
            Inputs[5 * i + 4] = p.Nu;
            return SabrStatus.Pending;
        }

        /// <summary>Fit a single smile on the CPU.</summary>
        public static SabrFit Fit(SabrSmile smile, double tolerance = 1e-10, int maxIterations = 100)
        {
            var batch = new SabrBatch(new[] { smile }, tolerance, maxIterations);
            batch.RunOnHost();
            return batch.Result(0);
        }

        /// <summary>Fit on the CPU using one worker by default, or up to the requested worker count.</summary>
        public void RunOnHost(int workers = 1)
        {
            void FitAt(int i) => SabrKernels.FitAt(i, Tolerance, MaxIterations, Offsets, Inputs, Points,
                Validation, Output, Residuals, Status, Iterations);
            if (workers < 1) throw new ArgumentOutOfRangeException(nameof(workers));
            if (workers == 1)
            {
                for (int i = 0; i < Count; ++i) FitAt(i);
            }
            else Parallel.For(0, Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, FitAt);
        }

        /// <summary>Launch through a HybRunner wrapper of SabrKernels. No host fallback.</summary>
        public void RunOnDevice(dynamic wrapped)
        {
            if (Count > 0)
                wrapped.FitArray(Count, Tolerance, MaxIterations, Offsets, Inputs, Points, Validation,
                    Output, Residuals, Status, Iterations);
        }

        /// <summary>Copy one result after the host run or synchronized device run.</summary>
        public SabrFit Result(int i)
        {
            var state = (SabrStatus)Status[i];
            if (state == SabrStatus.Pending) throw new InvalidOperationException("Run the batch first.");
            if (state is SabrStatus.InvalidInput or SabrStatus.Underdetermined or SabrStatus.NumericalFailure)
                return new SabrFit(state, Iterations[i], null, double.NaN, Array.Empty<double>());
            var p = new SabrParameters(Output[4 * i], Math.Max(0, Inputs[5 * i + 1]), Output[4 * i + 1], Output[4 * i + 2]);
            return new SabrFit(state, Iterations[i], p, Output[4 * i + 3], Residuals[Offsets[i]..Offsets[i + 1]]);
        }
    }
}
