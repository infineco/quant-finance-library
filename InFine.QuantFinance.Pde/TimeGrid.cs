using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// The time levels of a backward roll from maturity to valuation: ascending times <c>0 = Levels[0] &lt; ... &lt; Levels[m] = T</c>,
    /// every event time among them exactly, and for each step (from <c>Levels[j + 1]</c> down to <c>Levels[j]</c>) the weight
    /// <see cref="Theta"/> of the implicit operator. Rannacher damping steps are already split into their two implicit
    /// half-steps, so the levels are the steps actually taken.
    /// </summary>
    internal sealed class TimeGrid
    {
        private readonly double _tolerance;

        private TimeGrid(double[] levels, double[] theta, double tolerance)
        {
            Levels = levels;
            Theta = theta;
            _tolerance = tolerance;
        }

        /// <summary>Ascending time levels, <c>Levels[0] = 0</c>.</summary>
        public double[] Levels { get; }

        /// <summary>Per step <c>j</c> (landing on <c>Levels[j]</c>), the weight of the implicit operator.</summary>
        public double[] Theta { get; }

        /// <summary>Index of the top level (maturity).</summary>
        public int Top => Levels.Length - 1;

        /// <summary>The level index equal to <paramref name="time"/> (within a relative 1e-9 of the maturity), or -1.</summary>
        public int LevelOf(double time)
        {
            var index = Array.BinarySearch(Levels, time);
            if (index >= 0) return index;
            index = ~index;
            if (index < Levels.Length && Math.Abs(Levels[index] - time) <= _tolerance) return index;
            if (index > 0 && Math.Abs(Levels[index - 1] - time) <= _tolerance) return index - 1;
            return -1;
        }

        /// <summary>
        /// Builds the levels: boundaries at 0, the events strictly inside <c>(0, T)</c> (events closer than 1e-9 T to each
        /// other or to an end are merged) and <c>T</c>; each interval gets <c>max(1, round(timeSteps * length / T))</c>
        /// equal steps; with Crank-Nicolson the first <paramref name="dampingSteps"/> steps below every boundary (the
        /// payoff and each event) are two implicit half-steps.
        /// </summary>
        public static TimeGrid Create(double maturity, int timeSteps, IEnumerable<double> events, int dampingSteps, PdeScheme scheme)
        {
            var tolerance = 1e-9 * maturity;
            var inner = new List<double>();
            foreach (var e in events)
            {
                if (e > tolerance && e < maturity - tolerance) inner.Add(e);
            }
            inner.Sort();
            var boundaries = new List<double> { 0.0 };
            foreach (var e in inner)
            {
                if (e - boundaries[boundaries.Count - 1] > tolerance) boundaries.Add(e);
            }
            boundaries.Add(maturity);

            var implicitOnly = scheme == PdeScheme.ImplicitEuler;
            var levels = new List<double> { 0.0 };
            var thetas = new List<double>();
            for (var segment = 0; segment < boundaries.Count - 1; segment++)
            {
                var lo = boundaries[segment];
                var hi = boundaries[segment + 1];
                var steps = Math.Max(1, (int)Math.Round(timeSteps * (hi - lo) / maturity));
                var damped = implicitOnly ? 0 : Math.Min(dampingSteps, steps);
                for (var i = 0; i < steps; i++)
                {
                    var below = lo + (hi - lo) * i / steps;
                    var above = i == steps - 1 ? hi : lo + (hi - lo) * (i + 1) / steps;
                    var fromTop = steps - 1 - i;
                    if (fromTop < damped)
                    {
                        levels.Add(0.5 * (below + above));
                        thetas.Add(1.0);
                        levels.Add(above);
                        thetas.Add(1.0);
                    }
                    else
                    {
                        levels.Add(above);
                        thetas.Add(implicitOnly ? 1.0 : 0.5);
                    }
                }
            }
            return new TimeGrid(levels.ToArray(), thetas.ToArray(), tolerance);
        }
    }
}
