using System;
using InFine.QuantFinance.Random;
using InFine.QuantFinance.Random.DotNet;

namespace InFine.QuantFinance.Backtesting
{
    /// <summary>Seeded geometric Brownian motion and aggregation onto nested hedge grids.</summary>
    public static class HedgePaths
    {
        /// <summary>
        /// Generate path-major ex-dividend log returns. Drift is the annual total return before subtracting
        /// dividend yield. Each path uses a separate Philox sub-stream of the supplied seed.
        /// </summary>
        public static double[] LogReturns(int paths, int days, double maturity, double drift, double dividendYield,
            double realisedVolatility, ulong seed)
        {
            if (paths < 1) throw new ArgumentOutOfRangeException(nameof(paths));
            if (days < 1) throw new ArgumentOutOfRangeException(nameof(days));
            if (!double.IsFinite(maturity) || maturity <= 0) throw new ArgumentOutOfRangeException(nameof(maturity));
            if (!double.IsFinite(drift)) throw new ArgumentOutOfRangeException(nameof(drift));
            if (!double.IsFinite(dividendYield)) throw new ArgumentOutOfRangeException(nameof(dividendYield));
            if (!double.IsFinite(realisedVolatility) || realisedVolatility < 0)
                throw new ArgumentOutOfRangeException(nameof(realisedVolatility));

            double dt = maturity / days;
            double mean = (drift - dividendYield - 0.5 * realisedVolatility * realisedVolatility) * dt;
            double scale = realisedVolatility * Math.Sqrt(dt);
            var returns = new double[checked(paths * days)];
            var draws = new double[days + days % 2];
            for (int p = 0; p < paths; ++p)
            {
                var rng = new PhiloxGenerator(seed, (uint)p);
                rng.GenerateGaussians(GaussianTransformEnum.BoxMuller, mean, scale, draws.Length, draws);
                Array.Copy(draws, 0, returns, p * days, days);
            }
            return returns;
        }

        /// <summary>
        /// Aggregate path-major daily log returns to a time-major spot panel, excluding inception.
        /// Steps must divide the number of days. Summing in daily order preserves identical common dates.
        /// </summary>
        public static double[] Spots(double initialSpot, double[] logReturns, int paths, int steps)
        {
            ArgumentNullException.ThrowIfNull(logReturns);
            if (!double.IsFinite(initialSpot) || initialSpot <= 0) throw new ArgumentOutOfRangeException(nameof(initialSpot));
            if (paths < 1) throw new ArgumentOutOfRangeException(nameof(paths));
            if (steps < 1) throw new ArgumentOutOfRangeException(nameof(steps));
            int days = logReturns.Length / paths;
            if (days == 0 || logReturns.Length % paths != 0 || days % steps != 0)
                throw new ArgumentException("Every path must have an equal, whole number of days per step.", nameof(logReturns));

            int stride = days / steps;
            var panel = new double[paths * steps];
            for (int p = 0; p < paths; ++p)
            {
                double sum = 0.0;
                int index = p * days;
                for (int t = 0; t < steps; ++t)
                {
                    for (int i = 0; i < stride; ++i) sum += logReturns[index++];
                    panel[t * paths + p] = initialSpot * Math.Exp(sum);
                }
            }
            return panel;
        }
    }
}
