using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// Finite-difference pricer for European, American and Bermudan calls and puts under Black-Scholes with deterministic
    /// rates, a continuous dividend yield, discrete dividends and a volatility that may depend on time and spot (local
    /// volatility), in the spirit of QuantLib's <c>FdBlackScholesVanillaEngine</c>.
    /// <para>
    /// <b>Method.</b> The value solves <c>V_t + a V_xx + (r - q - a) V_x - r V = 0</c> in <c>x = ln S</c>,
    /// <c>a = sigma(t, S)^2 / 2</c> (see <see cref="FdmKernels"/>), on a non-uniform grid (<see cref="PdeGrid"/>) with a node
    /// on the strike and more nodes around the strike and the spot, between about five standard deviations around the
    /// forward (<see cref="PdeOptions.StandardDeviations"/>), with the Crank-Nicolson scheme started by fully implicit
    /// half-steps (<see cref="PdeOptions.DampingSteps"/>), restarted after each dividend and exercise date. Both ends are
    /// closed by the linearity of the value in S. For smooth data it is second order in space and time (the tests measure it);
    /// the price at the spot is read by cubic interpolation of the nodal values in <c>ln S</c>.
    /// </para>
    /// <para>
    /// <b>American exercise</b> is the projection <c>V = max(V, payoff)</c> after every time step, as QuantLib's
    /// <c>FdmAmericanStepCondition</c>. It is only first order in time (the exercise boundary is located to a time step), so
    /// the American price converges as <c>O(dt)</c> whatever the scheme (the error of the default 100 steps is a few 1e-3 of
    /// the price on the tests' cases, and its constant differs between implementations); refine <see cref="PdeOptions.TimeSteps"/> (it is cheap) or
    /// extrapolate for more. <b>Bermudan exercise</b> applies the same projection on the exercise dates only, which the time
    /// grid hits exactly.
    /// </para>
    /// <para>
    /// <b>Discrete dividends</b> (<see cref="PdeMarket.Dividends"/>) use the spot model documented on <see cref="Dividend"/>
    /// (the one of QuantLib's engine): at an ex-date the value function is shifted, <c>V(t-, S) = V(t+, S - D)</c>, by cubic
    /// interpolation. An American option may be exercised just before the dividend.
    /// </para>
    /// <para>Instances are immutable and thread-safe if the volatility function is; every call builds its own grid.</para>
    /// </summary>
    public sealed class FdBlackScholesVanillaEngine
    {
        private readonly PdeMarket _market;
        private readonly PdeOptions _options;

        /// <summary>Creates an engine for a market.</summary>
        /// <param name="market">Spot, volatility, rates and dividends.</param>
        /// <param name="options">Grid sizes and scheme (copied; null for the defaults of <see cref="PdeOptions"/>).</param>
        /// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
        public FdBlackScholesVanillaEngine(PdeMarket market, PdeOptions? options = null)
        {
            _market = market ?? throw new ArgumentNullException(nameof(market));
            _options = PdeOptionsCopy(options);
            _options.Validate();
        }

        /// <summary>European option expiring at <paramref name="maturity"/>.</summary>
        /// <param name="type">Call or put.</param>
        /// <param name="strike">Strike, positive.</param>
        /// <param name="maturity">Time to expiry in years, positive, on the clock of the market (rates, volatility, dividends).</param>
        public PdeResult European(OptionType type, double strike, double maturity) =>
            Price(type, strike, maturity, false, null);

        /// <summary>American option, exercisable at any time up to <paramref name="maturity"/>. See the class remarks for the time-discretisation error.</summary>
        public PdeResult American(OptionType type, double strike, double maturity) =>
            Price(type, strike, maturity, true, null);

        /// <summary>
        /// Bermudan option exercisable at the given times and at <paramref name="maturity"/>. A time at or before 0 is "now" (the
        /// option is worth at least its intrinsic value); times at maturity are redundant.
        /// </summary>
        /// <param name="type">Call or put.</param>
        /// <param name="strike">Strike, positive.</param>
        /// <param name="maturity">Time to expiry in years, positive.</param>
        /// <param name="exerciseTimes">Exercise times in <c>[0, maturity]</c>, in any order.</param>
        /// <exception cref="ArgumentOutOfRangeException">A time is outside <c>[0, maturity]</c>.</exception>
        public PdeResult Bermudan(OptionType type, double strike, double maturity, IReadOnlyList<double> exerciseTimes)
        {
            if (exerciseTimes == null) throw new ArgumentNullException(nameof(exerciseTimes));
            return Price(type, strike, maturity, false, exerciseTimes);
        }

        private PdeResult Price(OptionType type, double strike, double maturity, bool american, IReadOnlyList<double>? bermudan)
        {
            if (type != OptionType.Call && type != OptionType.Put)
                throw new ArgumentOutOfRangeException(nameof(type), type, "Option type must be Call or Put.");
            FdmSetup.RequireProduct(strike, maturity);
            var sign = (int)type;

            FdmSetup.Bounds(_market, _options, maturity, strike, out var lo, out var hi);
            var grid = PdeGrid.Create(lo, hi, _options.SpaceNodes, FdmSetup.Pins(_market.Spot, strike, lo, hi), _options.Density);

            var events = new List<double>(FdmSetup.DividendTimes(_market, maturity));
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
            var times = TimeGrid.Create(maturity, _options.TimeSteps, events, _options.DampingSteps, _options.Scheme);

            var conditions = FdmSetup.Conditions(_market, times, maturity, false, false);
            var payoff = FdmSetup.Payoff(grid, sign, strike);
            var exerciseNow = american;
            if (american)
            {
                conditions.Exercise = payoff;
            }
            else if (bermudan != null)
            {
                var at = new bool[times.Levels.Length];
                foreach (var t in exerciseTimes)
                {
                    var level = t <= 1e-9 * maturity ? 0 : times.LevelOf(t);
                    if (level >= 0 && level < times.Top) at[level] = true;
                }
                conditions.Exercise = payoff;
                conditions.ExerciseAt = at;
                exerciseNow = at[0];
            }

            var values = FdmSolver.Roll(_market, grid, times, payoff, null, null, conditions);
            var exerciseValue = exerciseNow ? Math.Max(sign * (_market.Spot - strike), 0.0) : double.NaN;
            return PdeResult.FromSolution(grid, values, _market, exerciseValue);
        }

        internal static PdeOptions PdeOptionsCopy(PdeOptions? options)
        {
            var source = options ?? new PdeOptions();
            return new PdeOptions
            {
                TimeSteps = source.TimeSteps,
                SpaceNodes = source.SpaceNodes,
                DampingSteps = source.DampingSteps,
                Scheme = source.Scheme,
                StandardDeviations = source.StandardDeviations,
                MinSpot = source.MinSpot,
                MaxSpot = source.MaxSpot,
                Density = source.Density,
            };
        }
    }
}
