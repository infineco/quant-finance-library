using System;
using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.Models.Concepts;
using InFine.QuantFinance.Payoffs.Concepts;
using InFine.QuantFinance.Scheduling;

namespace InFine.QuantFinance.Payoffs.Equity
{
    /// <summary>Fixed-strike arithmetic Asian payoffs with known observations.</summary>
    public static class SeasonedAsianMath
    {
        /// <summary>
        /// Undiscounted payoff on the equally weighted average of all known and future observations.
        /// Include today's fixing in history if scheduled and already observed. Pillar zero is never sampled.
        /// </summary>
        /// <param name="path">Spot path indexed from the valuation date. May be empty for a fully fixed option.</param>
        /// <param name="futureFixings">Strictly increasing positive pillar indices. Its length counts only future observations.</param>
        /// <param name="historicalSum">Finite, non-negative sum of known spots. Must be zero without history.</param>
        /// <param name="historicalCount">Number of known fixings. The combined count must be positive.</param>
        /// <param name="strike">Finite fixed strike.</param>
        /// <param name="sign">+1 for a call, -1 for a put.</param>
        public static double PathPayoff(double[] path, int[] futureFixings, double historicalSum, int historicalCount,
            double strike, int sign)
        {
            ArgumentNullException.ThrowIfNull(path);
            int totalCount = Validate(futureFixings, path.Length - 1, historicalSum, historicalCount, strike, sign);
            double sum = historicalSum;
            foreach (int fixing in futureFixings)
            {
                double spot = path[fixing];
                if (!double.IsFinite(spot) || spot < 0.0)
                    throw new ArgumentException("Fixing spots must be finite and non-negative.", nameof(path));
                sum += spot;
            }
            return Payoff(sum, totalCount, strike, sign);
        }

        [Kernel]
        internal static double Payoff(double sum, int totalCount, double strike, int sign)
        {
            return AsianMath.Payoff(sign, false, strike, sum / totalCount, 0.0);
        }

        internal static int Validate(int[] futureFixings, int lastPillar, double historicalSum, int historicalCount,
            double strike, int sign)
        {
            ArgumentNullException.ThrowIfNull(futureFixings);
            if (historicalCount < 0 || historicalCount > int.MaxValue - futureFixings.Length)
                throw new ArgumentOutOfRangeException(nameof(historicalCount));
            if (!double.IsFinite(historicalSum) || historicalSum < 0.0 || (historicalCount == 0 && historicalSum != 0.0))
                throw new ArgumentOutOfRangeException(nameof(historicalSum));
            if (historicalCount == 0 && futureFixings.Length == 0)
                throw new ArgumentException("At least one known or future fixing is required.", nameof(futureFixings));
            if (!double.IsFinite(strike))
                throw new ArgumentOutOfRangeException(nameof(strike));
            if (sign != 1 && sign != -1)
                throw new ArgumentOutOfRangeException(nameof(sign));

            int previous = 0;
            foreach (int fixing in futureFixings)
            {
                if (fixing <= previous || fixing > lastPillar)
                    throw new ArgumentException($"Fixings must increase strictly within [1, {lastPillar}].", nameof(futureFixings));
                previous = fixing;
            }
            return historicalCount + futureFixings.Length;
        }
    }

    /// <summary>
    /// Monte Carlo premiums for a fixed-strike arithmetic Asian. Each path starts from the same historical sum.
    /// Only future fixing spots are read. A fully observed option still uses the payment discount factor.
    /// Only plain Monte Carlo pricing is supported. Geometric controls and Greeks are unavailable.
    /// </summary>
    [HybridRegisterTemplate(Specialize = typeof(SeasonedAsianOption<ConstantRateDiscounting, LogBasedSpot<ArrayDoubleSpot>, ArrayPremium>))]
    [HybridRegisterTemplate(Specialize = typeof(SeasonedAsianOption<CurveDiscounting, LogBasedSpot<ArrayDoubleSpot>, ArrayPremium>))]
    public class SeasonedAsianOption<Discounting, Spot, Premium> : ISimulatable
        where Discounting : IDiscounting
        where Spot : ISpot
        where Premium : IPremium
    {
        readonly Spot _underlying;
        readonly Discounting _discounting;
        readonly Premium _premium;
        readonly int[] _futureFixings;
        readonly int _futureCount;
        readonly double _historicalSum;
        readonly int _totalCount;
        readonly int _maturity;
        readonly double _strike;
        readonly int _sign;

        /// <summary>
        /// Use the history and future pillars of <see cref="SeasonedAsianMath.PathPayoff"/>.
        /// Payment at <paramref name="maturity"/> must be on the schedule at or after the final fixing.
        /// Supply finite, non-negative simulated spots at the future pillars.
        /// </summary>
        public SeasonedAsianOption(Spot underlying, Discounting discounting, ISchedule schedule, Premium premium,
            int[] futureFixings, double historicalSum, int historicalCount, int maturity, double strike, int sign)
        {
            ArgumentNullException.ThrowIfNull(underlying);
            ArgumentNullException.ThrowIfNull(discounting);
            ArgumentNullException.ThrowIfNull(schedule);
            ArgumentNullException.ThrowIfNull(premium);
            if (maturity < 0 || maturity > schedule.PilarCount)
                throw new ArgumentOutOfRangeException(nameof(maturity));
            _totalCount = SeasonedAsianMath.Validate(futureFixings, maturity, historicalSum, historicalCount, strike, sign);
            _underlying = underlying;
            _discounting = discounting;
            _premium = premium;
            _futureFixings = (int[])futureFixings.Clone();
            _futureCount = futureFixings.Length;
            _historicalSum = historicalSum;
            _maturity = maturity;
            _strike = strike;
            _sign = sign;
        }

        /// <summary>Write discounted payoffs for paths in [simFrom, simTo).</summary>
        [Kernel]
        public void Simulate(int simFrom, int simTo)
        {
            for (alignedindex simId = VectorUnit.ID + simFrom; simId < simTo; simId += VectorUnit.Count)
            {
                double sum = _historicalSum;
                for (int k = 0; k < _futureCount; ++k)
                    sum += _underlying[simId, _futureFixings[k]];
                double payoff = SeasonedAsianMath.Payoff(sum, _totalCount, _strike, _sign);
                _premium[simId] = payoff * _discounting[simId, _maturity];
            }
        }
    }
}
