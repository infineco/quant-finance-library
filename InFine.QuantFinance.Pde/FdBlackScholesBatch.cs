using System;
using System.Threading.Tasks;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// A batch of European and American calls and puts priced together by the Black-Scholes finite-difference scheme of
    /// <see cref="FdBlackScholesVanillaEngine"/>, on the host or, one option per CUDA thread, on a GPU. Every option has
    /// its own spot, strike, maturity, volatility, rate, dividend yield, type and exercise style; all share the grid size
    /// and the scheme of one <see cref="PdeOptions"/>.
    /// <para>
    /// <b>Method.</b> The same as the engine, option by option (see <see cref="FdBlackScholesBatchKernels"/>): the grid of an
    /// option is the engine's grid for its own strike, spot and maturity (<see cref="PdeGrid.Create"/>, built here on the
    /// host), and the time loop is Crank-Nicolson with Rannacher damping steps, the American projection after every step,
    /// the value linear in S at both ends and the price, delta and gamma read at the spot from the cubic through the four
    /// nearest nodes. Constant coefficients per option: no local volatility, no discrete dividends, no Bermudan exercise
    /// (use the engine for those). The price, delta and gamma of an option equal those of
    /// <see cref="FdBlackScholesVanillaEngine"/> on <c>PdeMarket.BlackScholes(spot, rate, yield, volatility)</c> with the
    /// same options to a few units of the last bits (the engine reassembles its operator at every step; see
    /// <see cref="FdBlackScholesBatchKernels"/>).
    /// </para>
    /// <para>
    /// <b>Running it.</b> <see cref="RunOnHost"/> prices the options with plain C# on any machine (one option after the
    /// other, or in parallel, bit-for-bit the same result). <see cref="RunOnDevice"/> launches the Hybridizer entry point
    /// <see cref="FdBlackScholesBatchKernels.Price"/> through a <c>HybRunner</c> wrapper that the caller creates (this
    /// class names no Hybridizer type, so it loads on arm64 too):
    /// </para>
    /// <code>
    /// HybRunner runner = HybRunner.Cuda(satellitePath).SetDistrib(gridDimX, blockDimX);
    /// batch.RunOnDevice(runner.Wrap(new FdBlackScholesBatchKernels()));
    /// </code>
    /// <para>
    /// On a device the grids and the ten work arrays are interleaved (option <c>j</c> at offset <c>j</c>, stride
    /// <see cref="OptionCount"/>), which needs about <c>112 * NodeCount * OptionCount</c> bytes of device memory (22 KB per
    /// option at the default 200 nodes) and, because <c>HybRunner</c> copies every array to the device and back on each
    /// call, the same amount of transfer in both directions: price a very large book in several batches. The host run
    /// copies the grid of one option into contiguous buffers and uses the same kernel code with offset 0 and stride 1.
    /// </para>
    /// <para>
    /// Instances hold the grids and, once a run has needed them, the work arrays; they are not thread-safe (two runs at the
    /// same time would write the same results).
    /// </para>
    /// </summary>
    public sealed class FdBlackScholesBatch
    {
        private readonly int _count;
        private readonly int _nodes;
        private readonly int _timeSteps;
        private readonly int _dampingSteps;
        private readonly double _theta;

        private readonly int[] _sign;
        private readonly double[] _spot;
        private readonly double[] _strike;
        private readonly double[] _maturity;
        private readonly double[] _volatility;
        private readonly double[] _rate;
        private readonly double[] _dividendYield;
        private readonly int[] _american;

        // Grid of option j: node i at j + i * count.
        private readonly double[] _x;
        private readonly double[] _s;
        private readonly double[] _dplus;
        private readonly double[] _dminus;

        // Interleaved work arrays of the device run, allocated on first use.
        private double[]? _lowerExplicit;
        private double[]? _diagonalExplicit;
        private double[]? _upperExplicit;
        private double[]? _lowerImplicit;
        private double[]? _diagonalImplicit;
        private double[]? _upperImplicit;
        private double[]? _values;
        private double[]? _rhs;
        private double[]? _scratch;
        private double[]? _exercise;

        private FdBlackScholesBatch(int count, PdeOptions options)
        {
            _count = count;
            _nodes = options.SpaceNodes;
            _timeSteps = options.TimeSteps;
            var implicitOnly = options.Scheme == PdeScheme.ImplicitEuler;
            _theta = implicitOnly ? 1.0 : 0.5;
            _dampingSteps = implicitOnly ? 0 : options.DampingSteps;
            _sign = new int[count];
            _spot = new double[count];
            _strike = new double[count];
            _maturity = new double[count];
            _volatility = new double[count];
            _rate = new double[count];
            _dividendYield = new double[count];
            _american = new int[count];
            var cells = checked(count * _nodes);
            _x = new double[cells];
            _s = new double[cells];
            _dplus = new double[cells];
            _dminus = new double[cells];
            Price = new double[count];
            Delta = new double[count];
            Gamma = new double[count];
            Status = new int[count];
        }

        /// <summary>Number of options.</summary>
        public int OptionCount => _count;

        /// <summary>Number of grid nodes of every option (<see cref="PdeOptions.SpaceNodes"/>).</summary>
        public int NodeCount => _nodes;

        /// <summary>Number of time steps of every option (<see cref="PdeOptions.TimeSteps"/>).</summary>
        public int TimeSteps => _timeSteps;

        /// <summary>
        /// The price of each option, filled by <see cref="RunOnHost"/> or <see cref="RunOnDevice"/> (NaN for an option whose
        /// system was singular, see <see cref="Status"/>). The array belongs to the batch: read it, do not resize it.
        /// </summary>
        public double[] Price { get; }

        /// <summary><c>dV/dS</c> of each option at its spot, read from the grid like <see cref="PdeResult.Delta"/>.</summary>
        public double[] Delta { get; }

        /// <summary><c>d2V/dS2</c> of each option at its spot, read from the grid like <see cref="PdeResult.Gamma"/>.</summary>
        public double[] Gamma { get; }

        /// <summary>Per option, 0 if it was priced and otherwise the 1-based row of the zero pivot of a time step.</summary>
        public int[] Status { get; }

        /// <summary>
        /// Builds a batch: validates the options and computes the grid of each (in parallel, on the host).
        /// </summary>
        /// <param name="spot">Spot of each option, positive and finite.</param>
        /// <param name="strike">Strike of each option, positive and finite.</param>
        /// <param name="maturity">Time to expiry in years of each option, positive and finite.</param>
        /// <param name="volatility">Volatility of each option, finite and non-negative.</param>
        /// <param name="rate">Continuously compounded rate of each option, finite (may be negative).</param>
        /// <param name="dividendYield">Continuous dividend yield of each option, finite.</param>
        /// <param name="type">Call or put, for each option.</param>
        /// <param name="american">True for American exercise at any time up to maturity, false for European, for each option.</param>
        /// <param name="options">Grid sizes and scheme shared by the batch (copied; null for the defaults of <see cref="PdeOptions"/>).</param>
        /// <returns>The batch, ready for <see cref="RunOnHost"/> or <see cref="RunOnDevice"/>.</returns>
        /// <exception cref="ArgumentNullException">An array is null.</exception>
        /// <exception cref="ArgumentException">The arrays differ in length, there is no option, or the grid of an option cannot
        /// be built (for example a spot outside <see cref="PdeOptions.MinSpot"/> and <see cref="PdeOptions.MaxSpot"/>).</exception>
        /// <exception cref="ArgumentOutOfRangeException">A value or an option is out of range.</exception>
        public static FdBlackScholesBatch Create(double[] spot, double[] strike, double[] maturity, double[] volatility,
            double[] rate, double[] dividendYield, OptionType[] type, bool[] american, PdeOptions? options = null)
        {
            if (spot == null) throw new ArgumentNullException(nameof(spot));
            if (strike == null) throw new ArgumentNullException(nameof(strike));
            if (maturity == null) throw new ArgumentNullException(nameof(maturity));
            if (volatility == null) throw new ArgumentNullException(nameof(volatility));
            if (rate == null) throw new ArgumentNullException(nameof(rate));
            if (dividendYield == null) throw new ArgumentNullException(nameof(dividendYield));
            if (type == null) throw new ArgumentNullException(nameof(type));
            if (american == null) throw new ArgumentNullException(nameof(american));
            var count = spot.Length;
            if (count == 0) throw new ArgumentException("A batch needs at least one option.", nameof(spot));
            if (strike.Length != count || maturity.Length != count || volatility.Length != count || rate.Length != count ||
                dividendYield.Length != count || type.Length != count || american.Length != count)
                throw new ArgumentException("All per-option arrays must have the same length.");

            var copy = FdBlackScholesVanillaEngine.PdeOptionsCopy(options);
            copy.Validate();
            var batch = new FdBlackScholesBatch(count, copy);
            for (var j = 0; j < count; j++)
            {
                if (type[j] != OptionType.Call && type[j] != OptionType.Put)
                    throw new ArgumentOutOfRangeException(nameof(type), type[j], $"Option {j}: the type must be Call or Put.");
                FdmSetup.RequireProduct(strike[j], maturity[j]);
                if (!(spot[j] > 0.0) || !double.IsFinite(spot[j]))
                    throw new ArgumentOutOfRangeException(nameof(spot), spot[j], $"Option {j}: the spot must be positive and finite.");
                if (!(volatility[j] >= 0.0) || !double.IsFinite(volatility[j]))
                    throw new ArgumentOutOfRangeException(nameof(volatility), volatility[j], $"Option {j}: the volatility must be finite and non-negative.");
                if (!double.IsFinite(rate[j]))
                    throw new ArgumentOutOfRangeException(nameof(rate), rate[j], $"Option {j}: the rate must be finite.");
                if (!double.IsFinite(dividendYield[j]))
                    throw new ArgumentOutOfRangeException(nameof(dividendYield), dividendYield[j], $"Option {j}: the dividend yield must be finite.");
                batch._sign[j] = (int)type[j];
                batch._spot[j] = spot[j];
                batch._strike[j] = strike[j];
                batch._maturity[j] = maturity[j];
                batch._volatility[j] = volatility[j];
                batch._rate[j] = rate[j];
                batch._dividendYield[j] = dividendYield[j];
                batch._american[j] = american[j] ? 1 : 0;
            }
            batch.BuildGrids(copy);
            return batch;
        }

        private void BuildGrids(PdeOptions options)
        {
            var errors = new Exception?[_count];
            Parallel.For(0, _count, j =>
            {
                try
                {
                    var market = PdeMarket.BlackScholes(_spot[j], _rate[j], _dividendYield[j], _volatility[j]);
                    FdmSetup.Bounds(market, options, _maturity[j], _strike[j], out var lo, out var hi);
                    var grid = PdeGrid.Create(lo, hi, _nodes, FdmSetup.Pins(_spot[j], _strike[j], lo, hi), options.Density);
                    var k = j;
                    for (var i = 0; i < _nodes; i++)
                    {
                        _x[k] = grid.X[i];
                        _s[k] = grid.S[i];
                        _dplus[k] = grid.Dp[i];
                        _dminus[k] = grid.Dm[i];
                        k += _count;
                    }
                }
                catch (Exception e)
                {
                    errors[j] = e;
                }
            });
            for (var j = 0; j < _count; j++)
            {
                if (errors[j] != null)
                    throw new ArgumentException($"Option {j}: {errors[j]!.Message}", errors[j]);
            }
        }

        /// <summary>
        /// Prices the batch with plain C# (no Hybridizer, no GPU): for each option, its grid is copied into contiguous buffers
        /// and <see cref="FdBlackScholesBatchKernels.PriceOption"/> runs on them. Fills <see cref="Price"/>,
        /// <see cref="Delta"/>, <see cref="Gamma"/> and <see cref="Status"/>. The results do not depend on the number of
        /// threads.
        /// </summary>
        /// <param name="maxDegreeOfParallelism">Number of host threads, 1 (the default) for a sequential loop, 0 or less for one
        /// per core.</param>
        public void RunOnHost(int maxDegreeOfParallelism = 1)
        {
            if (maxDegreeOfParallelism == 1 || _count == 1)
            {
                var work = new HostWork(_nodes);
                for (var j = 0; j < _count; j++) PriceOnHost(j, work);
                return;
            }
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism <= 0 ? -1 : maxDegreeOfParallelism };
            Parallel.For(0, _count, parallel, () => new HostWork(_nodes), (j, state, work) =>
            {
                PriceOnHost(j, work);
                return work;
            }, _ => { });
        }

        private void PriceOnHost(int option, HostWork w)
        {
            var k = option;
            for (var i = 0; i < _nodes; i++)
            {
                w.X[i] = _x[k];
                w.S[i] = _s[k];
                w.Dplus[i] = _dplus[k];
                w.Dminus[i] = _dminus[k];
                k += _count;
            }
            Status[option] = FdBlackScholesBatchKernels.PriceOption(option, _sign, _spot, _strike, _maturity, _volatility, _rate,
                _dividendYield, _american, _timeSteps, _dampingSteps, _theta, _nodes,
                w.X, w.S, w.Dplus, w.Dminus, w.LowerExplicit, w.DiagonalExplicit, w.UpperExplicit,
                w.LowerImplicit, w.DiagonalImplicit, w.UpperImplicit, w.Values, w.Rhs, w.Scratch, w.Exercise,
                0, 1, Price, Delta, Gamma);
        }

        /// <summary>
        /// Prices the batch through the Hybridizer entry point <see cref="FdBlackScholesBatchKernels.Price"/>, with the grids
        /// and work arrays interleaved (option <c>j</c> at offset <c>j</c>, stride <see cref="OptionCount"/>), and fills
        /// <see cref="Price"/>, <see cref="Delta"/>, <see cref="Gamma"/> and <see cref="Status"/> (copied back by the
        /// runner). Needs the hybridized binary of the library (<c>InFine.QuantFinance_CUDA.dll</c>) and a CUDA device.
        /// </summary>
        /// <param name="wrappedKernels">The result of <c>HybRunner.Wrap(new FdBlackScholesBatchKernels())</c>; typed
        /// <c>dynamic</c> because this assembly's host code does not reference the Hybridizer types.</param>
        public void RunOnDevice(dynamic wrappedKernels)
        {
            if (wrappedKernels is null) throw new ArgumentNullException(nameof(wrappedKernels));
            var cells = _count * _nodes;
            _lowerExplicit ??= new double[cells];
            _diagonalExplicit ??= new double[cells];
            _upperExplicit ??= new double[cells];
            _lowerImplicit ??= new double[cells];
            _diagonalImplicit ??= new double[cells];
            _upperImplicit ??= new double[cells];
            _values ??= new double[cells];
            _rhs ??= new double[cells];
            _scratch ??= new double[cells];
            _exercise ??= new double[cells];
            wrappedKernels.Price(_count, _sign, _spot, _strike, _maturity, _volatility, _rate, _dividendYield, _american,
                _timeSteps, _dampingSteps, _theta, _nodes, _x, _s, _dplus, _dminus,
                _lowerExplicit, _diagonalExplicit, _upperExplicit, _lowerImplicit, _diagonalImplicit, _upperImplicit,
                _values, _rhs, _scratch, _exercise, Price, Delta, Gamma, Status);
        }

        private sealed class HostWork
        {
            public readonly double[] X, S, Dplus, Dminus;
            public readonly double[] LowerExplicit, DiagonalExplicit, UpperExplicit;
            public readonly double[] LowerImplicit, DiagonalImplicit, UpperImplicit;
            public readonly double[] Values, Rhs, Scratch, Exercise;

            public HostWork(int n)
            {
                X = new double[n];
                S = new double[n];
                Dplus = new double[n];
                Dminus = new double[n];
                LowerExplicit = new double[n];
                DiagonalExplicit = new double[n];
                UpperExplicit = new double[n];
                LowerImplicit = new double[n];
                DiagonalImplicit = new double[n];
                UpperImplicit = new double[n];
                Values = new double[n];
                Rhs = new double[n];
                Scratch = new double[n];
                Exercise = new double[n];
            }
        }
    }
}
