using System;
using System.Collections.Generic;
using System.Linq;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>Curve-fitted recombining trinomial lattice for dx = -a x dt + sigma dW.
    /// Times are year fractions. Rollback discounts over the interval before applying events at its start.</summary>
    public sealed class HullWhiteTree
    {
        private readonly double[] times;
        private readonly double[][] states, discounts, prices;
        private readonly int[][] centers;
        private readonly double[][] down, middle, up;

        /// <summary>Constructs an event-aligned grid, subdividing each event interval to at most maxTimeStep.
        /// Zero volatility and zero mean reversion are supported. The curve must have P(0)=1.</summary>
        public HullWhiteTree(double meanReversion, double volatility, Func<double, double> discountFactor,
            IReadOnlyList<double> eventTimes, double maxTimeStep = 0.05)
        {
            RequireNonNegative(meanReversion, nameof(meanReversion));
            RequireNonNegative(volatility, nameof(volatility));
            if (!(maxTimeStep > 0) || !double.IsFinite(maxTimeStep)) throw new ArgumentOutOfRangeException(nameof(maxTimeStep));
            if (discountFactor == null) throw new ArgumentNullException(nameof(discountFactor));
            if (eventTimes == null) throw new ArgumentNullException(nameof(eventTimes));
            if (eventTimes.Count == 0) throw new ArgumentException("Supply at least one positive event time.", nameof(eventTimes));
            foreach (double t in eventTimes) RequireNonNegative(t, nameof(eventTimes));
            var events = eventTimes.Append(0.0).Distinct().OrderBy(t => t).ToArray();
            if (events.Length < 2) throw new ArgumentException("Supply a positive horizon.", nameof(eventTimes));
            var grid = new List<double> { 0 };
            for (int i = 1; i < events.Length; i++)
            {
                double width = events[i] - events[i - 1];
                double count = Math.Ceiling(width / maxTimeStep);
                if (count > 10000 || grid.Count + count > 10001) throw new ArgumentException("Grid exceeds 10000 steps.");
                int n = (int)count;
                for (int j = 1; j <= n; j++) grid.Add(j == n ? events[i] : events[i - 1] + width * j / n);
            }
            times = grid.ToArray();
            int steps = times.Length - 1;
            states = new double[steps + 1][]; prices = new double[steps + 1][];
            discounts = new double[steps][]; centers = new int[steps][];
            down = new double[steps][]; middle = new double[steps][]; up = new double[steps][];
            states[0] = new[] { 0.0 }; prices[0] = new[] { 1.0 };
            if (Math.Abs(CheckedDiscount(0) - 1) > 1e-12) throw new ArgumentException("The curve must have P(0)=1.");
            for (int i = 0; i < steps; i++)
            {
                double dt = times[i + 1] - times[i], decay = Math.Exp(-meanReversion * dt);
                double z = 2 * meanReversion * dt;
                double variance = volatility * volatility * dt * (z < 1e-7 ? 1 - z / 2 + z * z / 6 : (1 - Math.Exp(-z)) / z);
                double spacing = Math.Sqrt(3 * variance);
                int size = states[i].Length;
                centers[i] = new int[size]; discounts[i] = new double[size];
                down[i] = new double[size]; middle[i] = new double[size]; up[i] = new double[size];
                int lo = 0, hi = 0;
                double sum = 0;
                for (int j = 0; j < size; j++)
                {
                    double mean = states[i][j] * decay;
                    int k = spacing == 0 ? 0 : checked((int)Math.Round(mean / spacing));
                    centers[i][j] = k;
                    lo = Math.Min(lo, k - (spacing == 0 ? 0 : 1)); hi = Math.Max(hi, k + (spacing == 0 ? 0 : 1));
                    double e = spacing == 0 ? 0 : mean / spacing - k;
                    down[i][j] = spacing == 0 ? 0 : (1.0 / 3 + e * e - e) / 2;
                    up[i][j] = spacing == 0 ? 0 : (1.0 / 3 + e * e + e) / 2;
                    middle[i][j] = 1 - down[i][j] - up[i][j];
                    discounts[i][j] = Math.Exp(-states[i][j] * dt);
                    sum += prices[i][j] * discounts[i][j];
                }
                if (hi - (long)lo > 100000) throw new ArgumentException("Event spacing creates an excessively wide lattice.");
                states[i + 1] = new double[hi - lo + 1]; prices[i + 1] = new double[hi - lo + 1];
                for (int j = 0; j < states[i + 1].Length; j++) states[i + 1][j] = (j + lo) * spacing;
                double scale = CheckedDiscount(times[i + 1]) / sum;
                if (!(scale > 0) || !double.IsFinite(scale)) throw new ArgumentException("Curve fit is not finite.");
                for (int j = 0; j < size; j++)
                {
                    centers[i][j] -= lo;
                    discounts[i][j] *= scale;
                    int k = centers[i][j];
                    double q = prices[i][j] * discounts[i][j];
                    prices[i + 1][k] += q * middle[i][j];
                    if (spacing != 0) { prices[i + 1][k - 1] += q * down[i][j]; prices[i + 1][k + 1] += q * up[i][j]; }
                }
            }
            double CheckedDiscount(double t)
            {
                double p = discountFactor(t);
                if (!(p > 0) || !double.IsFinite(p)) throw new ArgumentException("Discount factors must be finite and positive.");
                return p;
            }
        }

        public int StepCount => times.Length - 1;
        public double Time(int level) => times[level];
        public int NodeCount(int level) => states[level].Length;
        public double State(int level, int node) => states[level][node];
        public double StatePrice(int level, int node) => prices[level][node];
        public double StepDiscount(int level, int node) => discounts[level][node];
        /// <summary>Center destination index and down/middle/up probabilities. At sigma=0 only the center exists.</summary>
        public (int Center, double Down, double Middle, double Up) Transition(int level, int node)
            => (centers[level][node], down[level][node], middle[level][node], up[level][node]);
        /// <summary>Finds an exact event on the grid; no nearest-date rounding.</summary>
        public int Level(double time)
        {
            int i = Array.BinarySearch(times, time);
            if (i < 0) throw new ArgumentException("Time is not on the lattice grid.", nameof(time));
            return i;
        }
        /// <summary>Discounts next-level values one step. Does not mutate the input or apply cash flows/exercise.</summary>
        public double[] Rollback(int level, IReadOnlyList<double> nextValues)
        {
            if (level < 0 || level >= StepCount) throw new ArgumentOutOfRangeException(nameof(level));
            if (nextValues == null || nextValues.Count != NodeCount(level + 1)) throw new ArgumentException("Wrong next-level vector size.", nameof(nextValues));
            var result = new double[NodeCount(level)];
            for (int j = 0; j < result.Length; j++)
            {
                int k = centers[level][j];
                double v = middle[level][j] * nextValues[k];
                if (down[level][j] != 0) v += down[level][j] * nextValues[k - 1];
                if (up[level][j] != 0) v += up[level][j] * nextValues[k + 1];
                result[j] = discounts[level][j] * v;
            }
            return result;
        }
        internal static void RequireNonNegative(double value, string name)
        {
            if (value < 0 || !double.IsFinite(value)) throw new ArgumentOutOfRangeException(name);
        }
    }
}
