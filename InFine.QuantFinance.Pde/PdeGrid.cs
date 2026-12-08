using System;
using System.Collections.Generic;
using InFine.QuantFinance.Numerics;

namespace InFine.QuantFinance.Pde
{
    /// <summary>A location in log-spot where a grid should be fine: a strike, a barrier or the spot.</summary>
    public readonly struct GridPoint
    {
        /// <summary>Creates a concentration point.</summary>
        /// <param name="logSpot"><c>ln S</c> of the point.</param>
        /// <param name="required">A node sits exactly on the point (a kink or a discontinuity of the value: strike, barrier);
        /// otherwise the nodes are only denser around it (the spot, where Greeks are read).</param>
        public GridPoint(double logSpot, bool required)
        {
            LogSpot = logSpot;
            Required = required;
        }

        /// <summary><c>ln S</c> of the point.</summary>
        public double LogSpot { get; }

        /// <summary>Whether a node lies exactly on the point.</summary>
        public bool Required { get; }
    }

    /// <summary>
    /// A non-uniform grid in <c>x = ln S</c> with the spacings and spot values the finite-difference kernels read.
    /// Immutable. Build one with <see cref="Create"/>.
    /// </summary>
    public sealed class PdeGrid
    {
        internal readonly double[] X;
        internal readonly double[] S;
        internal readonly double[] Dp;
        internal readonly double[] Dm;

        private PdeGrid(double[] x, double[] dplus, double[] dminus)
        {
            X = x;
            Dp = dplus;
            Dm = dminus;
            S = new double[x.Length];
            for (var i = 0; i < x.Length; i++) S[i] = Math.Exp(x[i]);
        }

        /// <summary>Number of nodes.</summary>
        public int Size => X.Length;

        /// <summary>Node locations in log-spot, strictly increasing.</summary>
        public ReadOnlySpan<double> LogSpots => X;

        /// <summary>Node locations in spot, <c>exp</c> of <see cref="LogSpots"/>.</summary>
        public ReadOnlySpan<double> Spots => S;

        /// <summary>Spacing to the next node, <c>LogSpots[i + 1] - LogSpots[i]</c>; NaN for the last node.</summary>
        public ReadOnlySpan<double> Dplus => Dp;

        /// <summary>Spacing to the previous node; NaN for the first node.</summary>
        public ReadOnlySpan<double> Dminus => Dm;

        /// <summary>Index of the node whose log-spot equals <paramref name="logSpot"/> exactly, or -1.</summary>
        public int IndexOf(double logSpot)
        {
            var index = Array.BinarySearch(X, logSpot);
            return index >= 0 ? index : -1;
        }

        /// <summary>
        /// Builds a grid on <c>[start, end]</c> with <paramref name="size"/> nodes concentrated around the given points.
        /// <para>
        /// With one point it is exactly <see cref="Fdm1dMesher.Concentrating"/> (Tavella-Randall, QuantLib's
        /// <c>Concentrating1dMesher</c>). With several, the nodes equidistribute the density
        /// <c>sum_j 1 / sqrt(d^2 + (x - p_j)^2)</c>, the sum of the densities that give the sinh map of each point
        /// (<c>d = density * (end - start)</c>), so the spacing is about <c>d / ln-range</c> near every point and grows away
        /// from all of them; nodes are placed by inverting the cumulative density, and a required point is reached by the
        /// same piecewise-linear reparametrisation of the node index as the single-point grid. Points outside
        /// <c>[start, end]</c> are ignored; points closer than <c>1e-9 (end - start)</c> are merged (required wins).
        /// </para>
        /// </summary>
        /// <param name="start">Left end.</param>
        /// <param name="end">Right end, larger than <paramref name="start"/>.</param>
        /// <param name="size">Number of nodes, at least 4 plus one per required interior point.</param>
        /// <param name="points">Concentration points; may be empty (uniform grid).</param>
        /// <param name="density">Concentration width as a fraction of <c>end - start</c> (QuantLib's convention), positive;
        /// smaller is more concentrated.</param>
        /// <exception cref="ArgumentException">The interval is empty or not finite, or the nodes collapse in floating point.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is too small or <paramref name="density"/> is not positive.</exception>
        public static PdeGrid Create(double start, double end, int size, IReadOnlyList<GridPoint>? points, double density)
        {
            if (!double.IsFinite(start) || !double.IsFinite(end) || !(end > start))
                throw new ArgumentException("The interval must be finite with end > start.", nameof(end));
            if (size < 4)
                throw new ArgumentOutOfRangeException(nameof(size), size, "A grid needs at least 4 nodes.");
            if (!(density > 0.0) || !double.IsFinite(density))
                throw new ArgumentOutOfRangeException(nameof(density), density, "The density must be positive and finite.");

            var kept = Normalise(points, start, end);
            double[] x;
            if (kept.Count == 0)
            {
                x = LocationsOf(Fdm1dMesher.Uniform(start, end, size));
            }
            else if (kept.Count == 1)
            {
                x = LocationsOf(Fdm1dMesher.Concentrating(start, end, size, kept[0].LogSpot, density, kept[0].Required));
            }
            else
            {
                x = Multi(start, end, size, kept, density);
            }

            var n = x.Length;
            var dplus = new double[n];
            var dminus = new double[n];
            dminus[0] = double.NaN;
            dplus[n - 1] = double.NaN;
            for (var i = 0; i < n - 1; i++)
            {
                var h = x[i + 1] - x[i];
                if (!(h > 0.0))
                    throw new ArgumentException("The grid is degenerate: nodes are not strictly increasing in floating point.");
                dplus[i] = h;
                dminus[i + 1] = h;
            }
            return new PdeGrid(x, dplus, dminus);
        }

        private static List<GridPoint> Normalise(IReadOnlyList<GridPoint>? points, double start, double end)
        {
            var list = new List<GridPoint>();
            if (points == null) return list;
            foreach (var p in points)
            {
                if (double.IsFinite(p.LogSpot) && p.LogSpot >= start && p.LogSpot <= end) list.Add(p);
            }
            list.Sort((a, b) => a.LogSpot.CompareTo(b.LogSpot));
            var tolerance = 1e-9 * (end - start);
            var merged = new List<GridPoint>();
            foreach (var p in list)
            {
                if (merged.Count > 0 && p.LogSpot - merged[merged.Count - 1].LogSpot < tolerance)
                {
                    var previous = merged[merged.Count - 1];
                    if (p.Required && !previous.Required) merged[merged.Count - 1] = p;
                    continue;
                }
                merged.Add(p);
            }
            return merged;
        }

        private static double[] LocationsOf(Fdm1dMesher mesher)
        {
            var x = new double[mesher.Size];
            mesher.Locations.CopyTo(x);
            return x;
        }

        private static double[] Multi(double start, double end, int size, List<GridPoint> points, double density)
        {
            var d = density * (end - start);
            var count = points.Count;
            var centres = new double[count];
            for (var j = 0; j < count; j++) centres[j] = points[j].LogSpot;

            double Cumulative(double position)
            {
                var sum = 0.0;
                for (var j = 0; j < count; j++) sum += Math.Asinh((position - centres[j]) / d);
                return sum;
            }

            var w0 = Cumulative(start);
            var total = Cumulative(end) - w0;
            var last = size - 1;

            // Pinned nodes: the node nearest to the natural position of each required point, strictly increasing and
            // inside 1 .. last - 1.
            var pinnedIndex = new List<int>();
            var pinnedT = new List<double>();
            var pinnedPoint = new List<double>();
            var required = 0;
            foreach (var p in points)
            {
                if (p.Required && p.LogSpot > start && p.LogSpot < end) required++;
            }
            if (size < 4 + required)
                throw new ArgumentOutOfRangeException(nameof(size), size, "Not enough nodes for the required points.");
            var previousIndex = 0;
            var remaining = required;
            foreach (var p in points)
            {
                if (!p.Required || !(p.LogSpot > start) || !(p.LogSpot < end)) continue;
                remaining--;
                var t = (Cumulative(p.LogSpot) - w0) / total;
                var k = (int)(t * last + 0.5);
                k = Math.Max(k, previousIndex + 1);
                k = Math.Min(k, last - 1 - remaining);
                pinnedIndex.Add(k);
                pinnedT.Add(t);
                pinnedPoint.Add(p.LogSpot);
                previousIndex = k;
            }

            var x = new double[size];
            var segment = 0;
            var leftIndex = 0;
            var leftT = 0.0;
            for (var i = 1; i < last; i++)
            {
                while (segment < pinnedIndex.Count && i > pinnedIndex[segment])
                {
                    leftIndex = pinnedIndex[segment];
                    leftT = pinnedT[segment];
                    segment++;
                }
                if (segment < pinnedIndex.Count && i == pinnedIndex[segment])
                {
                    x[i] = pinnedPoint[segment];
                    continue;
                }
                var rightIndex = segment < pinnedIndex.Count ? pinnedIndex[segment] : last;
                var rightT = segment < pinnedIndex.Count ? pinnedT[segment] : 1.0;
                var target = w0 + (leftT + (rightT - leftT) * (i - leftIndex) / (rightIndex - leftIndex)) * total;
                var lo = start;
                var hi = end;
                for (var iteration = 0; iteration < 100; iteration++)
                {
                    var mid = 0.5 * (lo + hi);
                    if (Cumulative(mid) < target) lo = mid;
                    else hi = mid;
                }
                x[i] = 0.5 * (lo + hi);
            }
            x[0] = start;
            x[last] = end;
            return x;
        }
    }
}
