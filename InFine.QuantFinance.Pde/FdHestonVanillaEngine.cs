using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// Finite-difference pricer for European, American and Bermudan calls and puts under the Heston model,
    /// <c>dS = (r - q) S dt + sqrt(v) S dW1</c>, <c>dv = kappa (theta - v) dt + xi sqrt(v) dW2</c>, <c>d&lt;W1, W2&gt; = rho dt</c>,
    /// with deterministic rates, in the spirit of QuantLib's <c>FdHestonVanillaEngine</c>.
    /// <para>
    /// <b>Method.</b> The value solves, in <c>x = ln S</c> and the time to maturity <c>tau</c>,
    /// <c>u_tau = v/2 u_xx + (r - q - v/2) u_x + xi^2 v/2 u_vv + kappa (theta - v) u_v + rho xi v u_xv - r u</c>
    /// on a tensor grid: <c>x</c> on the non-uniform grid of <see cref="PdeGrid"/> (strike and spot are nodes, about five
    /// standard deviations around the forward of the expected average variance), <c>v</c> on <c>[0, v_max]</c> concentrated
    /// around <c>v = 0</c> and <c>v0</c> (<see cref="FdHestonOptions.VarianceStandardDeviations"/>). Space is discretised by
    /// the three-point stencils of <see cref="FdmKernels"/> and time by an alternating-direction-implicit scheme
    /// (<see cref="HestonAdiScheme"/>): the mixed derivative is explicit, the <c>x</c> and <c>v</c> directions are implicit
    /// and cost one tridiagonal solve per grid line (<c>TridiagonalKernels</c> of the Numerics project), so a step is
    /// linear in the number of nodes. The default modified Craig-Sneyd scheme (<c>theta = 1/3</c>) is second order in time
    /// and unconditionally stable in the presence of the mixed term; the first steps after the payoff are smoothed by fully
    /// implicit half-steps (<see cref="FdHestonOptions.DampingSteps"/>).
    /// </para>
    /// <para>
    /// <b>Boundaries.</b> There are no Dirichlet data. The spot axis is closed by the linearity of the value in <c>S</c>
    /// (zero gamma) at both ends. At <c>v = 0</c> (the Feller-type degenerate boundary, which the process may reach when
    /// <c>2 kappa theta &lt; xi^2</c>) the equation is used as it is: the diffusion terms vanish with <c>v</c> and what is left
    /// is the convection-reaction equation with the forward difference in <c>v</c>, upwind for the non-negative drift
    /// <c>kappa theta</c>, which is what QuantLib's <c>FdmHestonOp</c> does; no condition is imposed. At the upper end of
    /// <c>v</c> the value is taken linear in <c>v</c> with the backward (upwind) difference. In between, the drift of the
    /// variance is centred where the grid resolves it and upwinded where it does not (cell Peclet number above 2, close to
    /// <c>v = 0</c> for a violated Feller condition), so the implicit matrices stay M-matrices. See <see cref="HestonAdiSolver"/>.
    /// </para>
    /// <para>
    /// <b>American exercise</b> is the projection <c>V = max(V, payoff)</c> on the whole grid after every step, as in
    /// <see cref="FdBlackScholesVanillaEngine"/>: first order in time, so refine <see cref="FdHestonOptions.TimeSteps"/> or
    /// extrapolate. <b>Bermudan exercise</b> projects on the exercise dates only. Discrete dividends are not supported.
    /// </para>
    /// <para>Instances are immutable and thread-safe; every call builds its own grids and work arrays.</para>
    /// </summary>
    public sealed class FdHestonVanillaEngine
    {
        private readonly double _spot;
        private readonly HestonParameters _parameters;
        private readonly IRateFunction _rate;
        private readonly IRateFunction _dividendYield;
        private readonly FdHestonOptions _options;

        /// <summary>Creates an engine with constant rate and dividend yield.</summary>
        /// <param name="spot">Spot, positive and finite.</param>
        /// <param name="parameters">Heston parameters (see <see cref="HestonParameters.Validate"/>).</param>
        /// <param name="rate">Continuously compounded short rate.</param>
        /// <param name="dividendYield">Continuous dividend yield.</param>
        /// <param name="options">Grid sizes and scheme (copied; null for the defaults of <see cref="FdHestonOptions"/>).</param>
        public FdHestonVanillaEngine(double spot, HestonParameters parameters, double rate, double dividendYield,
            FdHestonOptions? options = null)
            : this(spot, parameters, new FlatRate(rate), new FlatRate(dividendYield), options)
        {
        }

        /// <summary>Creates an engine with deterministic rate and dividend yield functions of time.</summary>
        /// <param name="spot">Spot, positive and finite.</param>
        /// <param name="parameters">Heston parameters (see <see cref="HestonParameters.Validate"/>).</param>
        /// <param name="rate">Short rate, see <see cref="IRateFunction"/>.</param>
        /// <param name="dividendYield">Dividend yield.</param>
        /// <param name="options">Grid sizes and scheme (copied; null for the defaults of <see cref="FdHestonOptions"/>).</param>
        /// <exception cref="ArgumentOutOfRangeException">The spot, the parameters or an option is out of range.</exception>
        public FdHestonVanillaEngine(double spot, HestonParameters parameters, IRateFunction rate, IRateFunction dividendYield,
            FdHestonOptions? options = null)
        {
            if (!(spot > 0.0) || !double.IsFinite(spot))
                throw new ArgumentOutOfRangeException(nameof(spot), spot, "The spot must be positive and finite.");
            parameters.Validate();
            if (!double.IsFinite(parameters.Kappa) || !double.IsFinite(parameters.V0) || !double.IsFinite(parameters.Theta)
                || !double.IsFinite(parameters.Xi) || !double.IsFinite(parameters.Rho))
                throw new ArgumentOutOfRangeException(nameof(parameters), "The Heston parameters must be finite.");
            _spot = spot;
            _parameters = parameters;
            _rate = rate ?? throw new ArgumentNullException(nameof(rate));
            _dividendYield = dividendYield ?? throw new ArgumentNullException(nameof(dividendYield));
            _options = (options ?? new FdHestonOptions()).Copy();
            _options.Validate();
        }

        /// <summary>European option expiring at <paramref name="maturity"/>.</summary>
        /// <param name="type">Call or put.</param>
        /// <param name="strike">Strike, positive.</param>
        /// <param name="maturity">Time to expiry in years, positive.</param>
        public HestonPdeResult European(OptionType type, double strike, double maturity) =>
            Price(type, strike, maturity, false, null);

        /// <summary>American option, exercisable at any time up to <paramref name="maturity"/>. See the class remarks for the time-discretisation error.</summary>
        public HestonPdeResult American(OptionType type, double strike, double maturity) =>
            Price(type, strike, maturity, true, null);

        /// <summary>
        /// Bermudan option exercisable at the given times and at <paramref name="maturity"/> (see
        /// <see cref="FdBlackScholesVanillaEngine.Bermudan"/>).
        /// </summary>
        /// <param name="type">Call or put.</param>
        /// <param name="strike">Strike, positive.</param>
        /// <param name="maturity">Time to expiry in years, positive.</param>
        /// <param name="exerciseTimes">Exercise times in <c>[0, maturity]</c>, in any order.</param>
        /// <exception cref="ArgumentOutOfRangeException">A time is outside <c>[0, maturity]</c>.</exception>
        public HestonPdeResult Bermudan(OptionType type, double strike, double maturity, IReadOnlyList<double> exerciseTimes)
        {
            if (exerciseTimes == null) throw new ArgumentNullException(nameof(exerciseTimes));
            return Price(type, strike, maturity, false, exerciseTimes);
        }

        private HestonPdeResult Price(OptionType type, double strike, double maturity, bool american, IReadOnlyList<double>? bermudan)
        {
            if (type != OptionType.Call && type != OptionType.Put)
                throw new ArgumentOutOfRangeException(nameof(type), type, "Option type must be Call or Put.");
            FdmSetup.RequireProduct(strike, maturity);
            var sign = (int)type;
            var p = _parameters;

            // spot grid: the domain of a Black-Scholes market with the root-mean-square volatility of the expected variance
            var averageVariance = AverageVariance(maturity);
            var market = new PdeMarket(_spot, LocalVolatilities.Constant(Math.Sqrt(averageVariance)), _rate, _dividendYield);
            var domain = new PdeOptions { StandardDeviations = _options.StandardDeviations };
            FdmSetup.Bounds(market, domain, maturity, strike, out var lo, out var hi);
            var spotGrid = PdeGrid.Create(lo, hi, _options.SpaceNodes, FdmSetup.Pins(_spot, strike, lo, hi), _options.Density);

            // variance grid
            var vMax = VarianceBound(maturity);
            var varianceGrid = PdeGrid.Create(0.0, vMax, _options.VarianceNodes,
                new[] { new GridPoint(0.0, false), new GridPoint(p.V0, false) }, _options.VarianceDensity);

            // time grid, with the Bermudan dates as events
            var events = new List<double>();
            var exerciseTimes = new List<double>();
            if (bermudan != null)
            {
                foreach (var t in bermudan)
                {
                    if (!(t >= 0.0) || !(t <= maturity))
                        throw new ArgumentOutOfRangeException(nameof(bermudan), t, "Exercise times must lie in [0, maturity].");
                    exerciseTimes.Add(t);
                    events.Add(t);
                }
            }
            var times = TimeGrid.Create(maturity, _options.TimeSteps, events, _options.DampingSteps, PdeScheme.CrankNicolson);

            bool[]? exerciseAt = null;
            if (american)
            {
                exerciseAt = new bool[times.Levels.Length];
                for (var i = 0; i < exerciseAt.Length; i++) exerciseAt[i] = true;
            }
            else if (bermudan != null)
            {
                exerciseAt = new bool[times.Levels.Length];
                foreach (var t in exerciseTimes)
                {
                    var level = t <= 1e-9 * maturity ? 0 : times.LevelOf(t);
                    if (level >= 0 && level < times.Top) exerciseAt[level] = true;
                }
            }

            var nx = spotGrid.Size;
            var nv = varianceGrid.Size;
            var payoff = FdmSetup.Payoff(spotGrid, sign, strike);
            var values = new double[nx * nv];
            for (var j = 0; j < nv; j++) Array.Copy(payoff, 0, values, j * nx, nx);

            var solver = new HestonAdiSolver(spotGrid, varianceGrid, p.Kappa, p.Theta, p.Xi, p.Rho);
            var scheme = _options.Scheme;
            var theta = _options.EffectiveTheta;
            for (var j = times.Top - 1; j >= 0; j--)
            {
                var tHi = times.Levels[j + 1];
                var tLo = times.Levels[j];
                var dt = tHi - tLo;
                var rate = _rate.Integral(tLo, tHi) / dt;
                var yield = _dividendYield.Integral(tLo, tHi) / dt;
                if (times.Theta[j] >= 1.0) solver.Step(dt, rate, yield, HestonAdiScheme.Douglas, 1.0, values);
                else solver.Step(dt, rate, yield, scheme, theta, values);

                if (exerciseAt != null && exerciseAt[j])
                {
                    for (var v = 0; v < nv; v++)
                    {
                        var row = v * nx;
                        for (var i = 0; i < nx; i++)
                        {
                            if (payoff[i] > values[row + i]) values[row + i] = payoff[i];
                        }
                    }
                }
            }
            return new HestonPdeResult(spotGrid, varianceGrid, values, _spot, p.V0);
        }

        /// <summary><c>(1 / T) integral of E[v_t] dt</c>: the variance a Black-Scholes model would need to match the second moment of <c>ln S_T</c> to first order.</summary>
        private double AverageVariance(double maturity)
        {
            var p = _parameters;
            var kt = p.Kappa * maturity;
            var factor = kt > 1e-8 ? (1.0 - Math.Exp(-kt)) / kt : 1.0 - 0.5 * kt;
            return Math.Max(p.Theta + (p.V0 - p.Theta) * factor, 1e-12);
        }

        /// <summary>
        /// Upper end of the variance axis: the largest over time of <c>E[v_t] + n sd[v_t]</c> from the exact mean and variance of the
        /// square-root process, with <c>n</c> = <see cref="FdHestonOptions.VarianceStandardDeviations"/>, at least
        /// <c>2 max(v0, theta)</c> and 1e-4.
        /// </summary>
        private double VarianceBound(double maturity)
        {
            var p = _parameters;
            var best = 2.0 * Math.Max(p.V0, p.Theta);
            const int samples = 16;
            for (var k = 1; k <= samples; k++)
            {
                var t = maturity * k / samples;
                var e1 = Math.Exp(-p.Kappa * t);
                var e2 = e1 * e1;
                var mean = p.Theta + (p.V0 - p.Theta) * e1;
                var variance = p.V0 * p.Xi * p.Xi / p.Kappa * (e1 - e2)
                    + p.Theta * p.Xi * p.Xi / (2.0 * p.Kappa) * (1.0 - e1) * (1.0 - e1);
                best = Math.Max(best, mean + _options.VarianceStandardDeviations * Math.Sqrt(Math.Max(variance, 0.0)));
            }
            return Math.Max(best, 1e-4);
        }
    }
}
