using System;
using InFine.QuantFinance.Models.Concepts;
using InFine.QuantFinance.Models.Diffusion;

namespace InFine.QuantFinance.LongstaffSchwartz
{
    /// <summary>
    /// Simulated spot paths of <c>D</c> assets on a time grid, for the host Longstaff-Schwartz of
    /// <see cref="MultiFactorLongstaffSchwartz"/>.
    /// <para>
    /// Storage follows the library's structure-of-arrays rule and the multi-asset convention of
    /// <see cref="CorrelatedLogNormalMath"/>: the spot of asset <c>d</c> at grid time <c>t</c> is column <c>t * D + d</c>
    /// and the value of path <c>s</c> is at <c>Values[s + PathCount * column]</c>. Spots, not log-spots. Host side only: no
    /// Hybridizer type is involved.
    /// </para>
    /// </summary>
    public sealed class MultiAssetPaths
    {
        /// <summary>Allocates zero-filled storage.</summary>
        /// <param name="pathCount">Number of paths, at least 1.</param>
        /// <param name="timeCount">Number of grid times (time 0 included), at least 2.</param>
        /// <param name="assetCount">Number of assets D, at least 1.</param>
        public MultiAssetPaths(int pathCount, int timeCount, int assetCount)
        {
            if (pathCount < 1) throw new ArgumentOutOfRangeException(nameof(pathCount), pathCount, "At least one path is required.");
            if (timeCount < 2) throw new ArgumentOutOfRangeException(nameof(timeCount), timeCount, "At least two grid times are required.");
            if (assetCount < 1) throw new ArgumentOutOfRangeException(nameof(assetCount), assetCount, "At least one asset is required.");
            PathCount = pathCount;
            TimeCount = timeCount;
            AssetCount = assetCount;
            Values = new double[checked(pathCount * timeCount * assetCount)];
        }

        /// <summary>Number of paths.</summary>
        public int PathCount { get; }

        /// <summary>Number of grid times, time 0 included.</summary>
        public int TimeCount { get; }

        /// <summary>Number of assets D.</summary>
        public int AssetCount { get; }

        /// <summary>The storage, <c>Values[path + PathCount * (time * D + asset)]</c>. Shared, not a copy.</summary>
        public double[] Values { get; }

        /// <summary>Spot of an asset on a path at a grid time.</summary>
        public double this[int path, int time, int asset]
        {
            get { return Values[path + PathCount * (time * AssetCount + asset)]; }
            set { Values[path + PathCount * (time * AssetCount + asset)] = value; }
        }

        /// <summary>Copies the D spots of one path at one grid time into <paramref name="destination"/> (from index 0).</summary>
        public void GetSpots(int path, int time, double[] destination)
        {
            int index = path + PathCount * time * AssetCount;
            for (int d = 0; d < AssetCount; ++d, index += PathCount)
                destination[d] = Values[index];
        }

        /// <summary>
        /// Simulates correlated Black-Scholes assets with the exact log-normal step of
        /// <see cref="CorrelatedLogNormalMath.DiffusePath"/> (the arithmetic of the GPU diffusion
        /// <see cref="CorrelatedLogNormalDiffusion{Rate, LogSpot, Brownian, Schedule}"/>):
        /// <c>dS_d / S_d = (r - q_d) dt + sigma_d dW_d</c>, with <c>d&lt;W_i, W_j&gt; = C_ij dt</c>.
        /// </summary>
        /// <param name="spots">Initial spots S_d(0), positive, D entries.</param>
        /// <param name="volatilities">Volatilities, D entries.</param>
        /// <param name="dividendYields">Continuous dividend yields, D entries.</param>
        /// <param name="rate">Flat risk-free rate (the drift of every asset is <c>rate - dividend yield</c>).</param>
        /// <param name="correlation">Factorised correlation of dimension D.</param>
        /// <param name="times">Increasing grid times, <c>times[0]</c> is the valuation date; at least two.</param>
        /// <param name="pathCount">Number of paths.</param>
        /// <param name="fillNormals">
        /// Called once per path with an array of <c>(times.Length - 1) * D</c> entries to fill with independent standard normals,
        /// the draw of asset d on step t at index <c>t * D + d</c>. Passing the generator as a callback lets the caller choose the
        /// generator and the variance reduction (antithetic draws, quasi-random numbers) and keeps memory flat.
        /// </param>
        public static MultiAssetPaths SimulateBlackScholes(double[] spots, double[] volatilities, double[] dividendYields, double rate,
            CholeskyCorrelation correlation, double[] times, int pathCount, Action<double[]> fillNormals)
        {
            if (spots == null) throw new ArgumentNullException(nameof(spots));
            if (volatilities == null) throw new ArgumentNullException(nameof(volatilities));
            if (dividendYields == null) throw new ArgumentNullException(nameof(dividendYields));
            if (correlation == null) throw new ArgumentNullException(nameof(correlation));
            if (times == null) throw new ArgumentNullException(nameof(times));
            if (fillNormals == null) throw new ArgumentNullException(nameof(fillNormals));
            int d = correlation.Dimension;
            if (spots.Length != d || volatilities.Length != d || dividendYields.Length != d)
                throw new ArgumentException($"Spots, volatilities and dividend yields must have {d} entries.");
            if (times.Length < 2) throw new ArgumentException("At least two grid times are required.", nameof(times));
            for (int i = 0; i < d; ++i)
            {
                if (!(spots[i] > 0.0) || double.IsInfinity(spots[i]))
                    throw new ArgumentOutOfRangeException(nameof(spots), "Spots must be positive and finite.");
                if (!(volatilities[i] >= 0.0) || double.IsInfinity(volatilities[i]))
                    throw new ArgumentOutOfRangeException(nameof(volatilities), "Volatilities must be finite and non-negative.");
            }
            int steps = times.Length - 1;
            var dt = new double[steps];
            var stepRates = new double[steps];
            for (int t = 0; t < steps; ++t)
            {
                dt[t] = times[t + 1] - times[t];
                if (!(dt[t] > 0.0)) throw new ArgumentException("Grid times must be strictly increasing.", nameof(times));
                stepRates[t] = rate;
            }

            var paths = new MultiAssetPaths(pathCount, times.Length, d);
            var logSpot0 = new double[d];
            for (int i = 0; i < d; ++i) logSpot0[i] = Math.Log(spots[i]);
            var normals = new double[steps * d];
            var logPath = new double[times.Length * d];
            for (int s = 0; s < pathCount; ++s)
            {
                fillNormals(normals);
                CorrelatedLogNormalMath.DiffusePath(logSpot0, volatilities, dividendYields, correlation.Lower, d, dt, stepRates, steps, normals, logPath);
                for (int c = 0; c < logPath.Length; ++c)
                    paths.Values[s + pathCount * c] = Math.Exp(logPath[c]);
            }
            return paths;
        }
    }
}
