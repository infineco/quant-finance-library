using System;

namespace InFine.QuantFinance.Numerics
{
    /// <summary>
    /// A one-dimensional grid for finite-difference schemes: the node locations and the spacings to the neighbours that the
    /// non-uniform second-derivative stencil needs. Immutable. Mirrors QuantLib's <c>Fdm1dMesher</c>, built by
    /// <see cref="Uniform"/> (QuantLib <c>Uniform1dMesher</c>) or <see cref="Concentrating"/> (QuantLib
    /// <c>Concentrating1dMesher</c>). Host-side code: it validates and allocates; kernels read the arrays it exposes.
    /// </summary>
    public sealed class Fdm1dMesher
    {
        private readonly double[] _locations;
        private readonly double[] _dplus;
        private readonly double[] _dminus;

        private Fdm1dMesher(double[] locations)
        {
            _locations = locations;
            var n = locations.Length;
            _dplus = new double[n];
            _dminus = new double[n];
            _dminus[0] = double.NaN;
            _dplus[n - 1] = double.NaN;
            for (var i = 0; i < n - 1; i++)
            {
                var h = locations[i + 1] - locations[i];
                if (!(h > 0.0))
                    throw new ArgumentException("The grid is degenerate: nodes are not strictly increasing in floating point (size too large or density too small for the interval).");
                _dplus[i] = h;
                _dminus[i + 1] = h;
            }
        }

        /// <summary>Number of nodes.</summary>
        public int Size => _locations.Length;

        /// <summary>First node, <c>Locations[0]</c>.</summary>
        public double Start => _locations[0];

        /// <summary>Last node, <c>Locations[Size - 1]</c>.</summary>
        public double End => _locations[_locations.Length - 1];

        /// <summary>Node locations, strictly increasing, the first exactly <see cref="Start"/> and the last exactly <see cref="End"/>.</summary>
        public ReadOnlySpan<double> Locations => _locations;

        /// <summary>
        /// Spacing to the next node, <c>Dplus[i] = Locations[i + 1] - Locations[i]</c>; NaN for the last node (as QuantLib's
        /// <c>Null&lt;Real&gt;</c>), where there is no right neighbour.
        /// </summary>
        public ReadOnlySpan<double> Dplus => _dplus;

        /// <summary>
        /// Spacing to the previous node, <c>Dminus[i] = Locations[i] - Locations[i - 1]</c>; NaN for the first node, where there
        /// is no left neighbour.
        /// </summary>
        public ReadOnlySpan<double> Dminus => _dminus;

        /// <summary>
        /// Uniform grid of <paramref name="size"/> nodes on <c>[start, end]</c>: <c>start + i (end - start) / (size - 1)</c>,
        /// with the last node set to <paramref name="end"/> exactly. Same nodes as QuantLib's <c>Uniform1dMesher</c>.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="start"/> or <paramref name="end"/> is not finite or
        /// <paramref name="end"/> is not larger than <paramref name="start"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is below 2.</exception>
        public static Fdm1dMesher Uniform(double start, double end, int size)
        {
            ValidateInterval(start, end, size);
            var x = new double[size];
            var dx = (end - start) / (size - 1);
            for (var i = 0; i < size; i++) x[i] = start + i * dx;
            x[0] = start;
            x[size - 1] = end;
            return new Fdm1dMesher(x);
        }

        /// <summary>
        /// Grid on <c>[start, end]</c> with nodes concentrated around <paramref name="point"/> (Tavella-Randall), the same
        /// construction as QuantLib 1.44's <c>Concentrating1dMesher(start, end, size, (point, density), requirePoint)</c>.
        /// <para>
        /// With <c>d = density * (end - start)</c>, <c>c1 = asinh((start - point) / d)</c> and
        /// <c>c2 = asinh((end - point) / d)</c>, node <c>i</c> is <c>point + d sinh(c1 (1 - t) + c2 t)</c> with
        /// <c>t = i / (size - 1)</c>: uniform in the sinh-transformed variable, so the spacing is smallest at
        /// <paramref name="point"/> and grows away from it. A small <paramref name="density"/> concentrates strongly; a large
        /// one tends to a uniform grid.
        /// </para>
        /// <para>
        /// With <paramref name="requirePoint"/> a node lies exactly on <paramref name="point"/>: <c>t</c> is replaced by a
        /// piecewise-linear map of the node index that sends the node nearest to the natural position of the point to the
        /// point itself, which slightly shifts the other nodes. When <paramref name="point"/> is <paramref name="start"/> or
        /// <paramref name="end"/> that node already exists and nothing changes.
        /// </para>
        /// </summary>
        /// <param name="start">Left end.</param>
        /// <param name="end">Right end, larger than <paramref name="start"/>.</param>
        /// <param name="size">Number of nodes, at least 2 (at least 3 when an interior point is required).</param>
        /// <param name="point">Concentration point, within <c>[start, end]</c>: a strike, spot or barrier.</param>
        /// <param name="density">Concentration width as a fraction of <c>end - start</c>, positive and finite (QuantLib's
        /// convention; its python default is 0.1). Smaller is more concentrated.</param>
        /// <param name="requirePoint">Force a node exactly on <paramref name="point"/>.</param>
        /// <exception cref="ArgumentException">An argument is not finite, the interval is empty, the point is outside it, or the
        /// nodes collapse in floating point (extremely small density).</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is too small or <paramref name="density"/>
        /// is not positive.</exception>
        public static Fdm1dMesher Concentrating(double start, double end, int size, double point, double density, bool requirePoint)
        {
            ValidateInterval(start, end, size);
            if (!double.IsFinite(point) || point < start || point > end)
                throw new ArgumentException("The concentration point must lie within [start, end].", nameof(point));
            if (!(density > 0.0) || !double.IsFinite(density))
                throw new ArgumentOutOfRangeException(nameof(density), density, "The density must be positive and finite.");
            var interior = point > start && point < end;
            if (requirePoint && interior && size < 3)
                throw new ArgumentOutOfRangeException(nameof(size), size, "An interior point needs at least 3 nodes.");

            var d = density * (end - start);
            var c1 = Math.Asinh((start - point) / d);
            var c2 = Math.Asinh((end - point) / d);
            var last = size - 1;
            var dx = 1.0 / last;

            // Piecewise-linear map of the node index to t in [0, 1]: (0, 0), (k, z0), (last, 1), with z0 the value of t
            // at which the unmodified grid crosses the point and k the node nearest to it.
            var pinned = -1;
            var z0 = 0.0;
            if (requirePoint && interior)
            {
                z0 = -c1 / (c2 - c1);
                pinned = Math.Max(Math.Min((int)(z0 * last + 0.5), size - 2), 1);
            }

            var x = new double[size];
            for (var i = 1; i < last; i++)
            {
                double t;
                if (pinned < 0) t = i * dx;
                else if (i <= pinned) t = z0 * i / pinned;
                else t = z0 + (1.0 - z0) * (i - pinned) / (last - pinned);
                x[i] = point + d * Math.Sinh(c1 * (1.0 - t) + c2 * t);
            }
            if (pinned > 0) x[pinned] = point;
            x[0] = start;
            x[last] = end;
            return new Fdm1dMesher(x);
        }

        private static void ValidateInterval(double start, double end, int size)
        {
            if (!double.IsFinite(start) || !double.IsFinite(end) || !(end > start))
                throw new ArgumentException("The interval must be finite with end > start.", nameof(end));
            if (size < 2)
                throw new ArgumentOutOfRangeException(nameof(size), size, "A grid needs at least 2 nodes.");
        }
    }
}
