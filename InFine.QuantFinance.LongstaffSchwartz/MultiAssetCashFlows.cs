using System;

namespace InFine.QuantFinance.LongstaffSchwartz
{
    /// <summary>
    /// Exercise value of a multi-asset American or Bermudan option as a function of the spots of its D underlyings at the
    /// exercise date, for <see cref="MultiFactorLongstaffSchwartz"/>.
    /// <para>
    /// This is the host-side counterpart of <see cref="ICashFlowSource"/>, which is indexed by a Hybridizer
    /// <c>alignedindex</c> (a vector lane of a device path) and therefore cannot be called, or even loaded, without the Hybridizer
    /// runtime. Here the sample is a path at one date and implementations are plain managed code.
    /// </para>
    /// </summary>
    public interface IMultiAssetCashFlowSource
    {
        /// <summary>Number of underlyings D.</summary>
        int AssetCount { get; }

        /// <summary>Immediate exercise value (non-negative), given the D spots at the exercise date.</summary>
        double FlowIfExercise(double[] spots);
    }

    /// <summary>
    /// Call on the maximum of D assets, <c>max(0, max_d S_d - K)</c>: the benchmark of Broadie-Glasserman and
    /// Andersen-Broadie (Bermudan max call on 2, 3 or 5 assets).
    /// </summary>
    public sealed class MaxCallCashFlow : IMultiAssetCashFlowSource
    {
        /// <summary>Creates the payoff.</summary>
        /// <param name="strike">Strike.</param>
        /// <param name="assetCount">Number of assets D, at least 1.</param>
        public MaxCallCashFlow(double strike, int assetCount)
        {
            if (assetCount < 1) throw new ArgumentOutOfRangeException(nameof(assetCount), assetCount, "At least one asset is required.");
            Strike = strike;
            AssetCount = assetCount;
        }

        /// <summary>Strike K.</summary>
        public double Strike { get; }

        /// <inheritdoc />
        public int AssetCount { get; }

        /// <inheritdoc />
        public double FlowIfExercise(double[] spots)
        {
            double max = spots[0];
            for (int d = 1; d < AssetCount; ++d)
                if (spots[d] > max) max = spots[d];
            return Math.Max(0.0, max - Strike);
        }
    }

    /// <summary>
    /// Call or put on a weighted arithmetic basket, <c>max(0, +-(sum_d w_d S_d - K))</c>. With one asset and weight 1 it is the
    /// plain American call or put.
    /// </summary>
    public sealed class BasketCashFlow : IMultiAssetCashFlowSource
    {
        readonly double[] _weights;

        /// <summary>Creates the payoff.</summary>
        /// <param name="weights">Weight of each asset, at least one (copied).</param>
        /// <param name="strike">Strike on the basket value.</param>
        /// <param name="isCall">True for the call <c>max(0, B - K)</c>, false for the put <c>max(0, K - B)</c>.</param>
        public BasketCashFlow(double[] weights, double strike, bool isCall)
        {
            if (weights == null) throw new ArgumentNullException(nameof(weights));
            if (weights.Length < 1) throw new ArgumentException("At least one asset is required.", nameof(weights));
            _weights = (double[])weights.Clone();
            Strike = strike;
            IsCall = isCall;
        }

        /// <summary>Strike on the basket value.</summary>
        public double Strike { get; }

        /// <summary>True for a call on the basket, false for a put.</summary>
        public bool IsCall { get; }

        /// <inheritdoc />
        public int AssetCount { get { return _weights.Length; } }

        /// <inheritdoc />
        public double FlowIfExercise(double[] spots)
        {
            double basket = 0.0;
            for (int d = 0; d < _weights.Length; ++d)
                basket += _weights[d] * spots[d];
            return Math.Max(0.0, IsCall ? basket - Strike : Strike - basket);
        }
    }
}
