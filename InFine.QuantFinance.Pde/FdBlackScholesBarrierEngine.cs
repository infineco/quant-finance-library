using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Pde
{
    /// <summary>Direction and kind of a single barrier.</summary>
    public enum BarrierType
    {
        /// <summary>Knocked in when the spot falls to the barrier (barrier below the spot).</summary>
        DownIn = 0,

        /// <summary>Knocked out when the spot falls to the barrier (barrier below the spot).</summary>
        DownOut = 1,

        /// <summary>Knocked in when the spot rises to the barrier (barrier above the spot).</summary>
        UpIn = 2,

        /// <summary>Knocked out when the spot rises to the barrier (barrier above the spot).</summary>
        UpOut = 3,
    }

    /// <summary>
    /// Finite-difference pricer for European single-barrier calls and puts (the eight types of
    /// <see cref="BarrierKernels"/>), with a rebate, under the same market and scheme as
    /// <see cref="FdBlackScholesVanillaEngine"/> (volatility function, rates, discrete dividends).
    /// <para>
    /// <b>Rebate convention</b> (that of the closed forms): a knock-out option pays the rebate at the instant (continuous
    /// monitoring) or on the monitoring date (discrete) the barrier is hit; a knock-in option pays the rebate at expiry if the
    /// barrier was never hit. The payoff of an activated option is paid at expiry.
    /// </para>
    /// <para>
    /// <b>Continuous monitoring</b> (no monitoring dates): the barrier is an end of the grid with a Dirichlet condition. A
    /// knock-out takes the rebate there at every time and the payoff at maturity elsewhere. A knock-in is solved directly,
    /// not as the vanilla minus a knock-out: the vanilla is first rolled on its own grid (which has a node on the barrier) and
    /// its value at the barrier at each time level is recorded; the knock-in is then rolled on the barrier grid with that
    /// value as Dirichlet condition and the rebate as terminal value, so it needs no closed form and works with a local
    /// volatility. A spot already at or beyond the barrier gives the vanilla price for a knock-in and the rebate for a
    /// knock-out. With discrete dividends, a dividend that carries the stock through the barrier counts as hitting it (a knock-out is
    /// worth its rebate there, a knock-in becomes the vanilla at the stock after the dividend).
    /// </para>
    /// <para>
    /// <b>Discrete monitoring</b> (monitoring dates given): the barrier is not a boundary; the grid has a node exactly on it
    /// and on each monitoring date the nodes at and beyond the barrier are knocked out (the node on the barrier takes the
    /// average of its value and the rebate, which keeps the barrier position second-order accurate; hitting exactly counts).
    /// The time grid hits the dates. A knock-in is the vanilla minus the knock-out plus the discounted rebate claim (three
    /// rolls on the same grid, all linear). The maturity may be a monitoring date; dates must lie in <c>(0, maturity]</c>. If
    /// a dividend falls on a monitoring date, the stock is observed after the dividend. A discretely monitored knock-out
    /// is worth more than the continuously monitored one (hits between dates are missed); the Broadie-Glasserman-Kou shift
    /// <c>H exp(+- 0.5826 sigma sqrt(dt))</c> of the barrier in the continuous closed form is only a first-order
    /// approximation of the difference. The monitoring dates are time-grid nodes and the
    /// time steps are shared out over the intervals in proportion to their length (at least one each). Every date restarts
    /// the Rannacher damping (two implicit half-steps per damping step), so with many dates and few steps per interval the
    /// scheme tends to implicit Euler: keep <see cref="PdeOptions.TimeSteps"/> at least about 8 times the number of dates
    /// (the tests: 52 dates on 416 steps are within 4e-4 of the exact-transition reference on a price of 0.41).
    /// </para>
    /// <para>Only European exercise is supported. Instances are immutable and thread-safe if the volatility function is.</para>
    /// </summary>
    public sealed class FdBlackScholesBarrierEngine
    {
        private readonly PdeMarket _market;
        private readonly PdeOptions _options;

        /// <summary>Creates an engine for a market.</summary>
        /// <param name="market">Spot, volatility, rates and dividends.</param>
        /// <param name="options">Grid sizes and scheme (copied; null for the defaults of <see cref="PdeOptions"/>).</param>
        public FdBlackScholesBarrierEngine(PdeMarket market, PdeOptions? options = null)
        {
            _market = market ?? throw new ArgumentNullException(nameof(market));
            _options = FdBlackScholesVanillaEngine.PdeOptionsCopy(options);
            _options.Validate();
        }

        /// <summary>Prices a single-barrier option.</summary>
        /// <param name="type">Call or put.</param>
        /// <param name="strike">Strike, positive.</param>
        /// <param name="barrierType">Direction and kind.</param>
        /// <param name="barrier">Barrier level, positive.</param>
        /// <param name="rebate">Rebate, non-negative, see the class remarks for when it is paid.</param>
        /// <param name="maturity">Time to expiry in years, positive.</param>
        /// <param name="monitoringTimes">Discrete monitoring times in <c>(0, maturity]</c>, or null for continuous monitoring.</param>
        public PdeResult Price(OptionType type, double strike, BarrierType barrierType, double barrier, double rebate,
            double maturity, IReadOnlyList<double>? monitoringTimes = null)
        {
            if (type != OptionType.Call && type != OptionType.Put)
                throw new ArgumentOutOfRangeException(nameof(type), type, "Option type must be Call or Put.");
            if (barrierType < BarrierType.DownIn || barrierType > BarrierType.UpOut)
                throw new ArgumentOutOfRangeException(nameof(barrierType), barrierType, "Unknown barrier type.");
            FdmSetup.RequireProduct(strike, maturity);
            if (!(barrier > 0.0) || !double.IsFinite(barrier))
                throw new ArgumentOutOfRangeException(nameof(barrier), barrier, "The barrier must be positive and finite.");
            if (!(rebate >= 0.0) || !double.IsFinite(rebate))
                throw new ArgumentOutOfRangeException(nameof(rebate), rebate, "The rebate must be finite and non-negative.");

            var isUp = barrierType == BarrierType.UpIn || barrierType == BarrierType.UpOut;
            var isIn = barrierType == BarrierType.DownIn || barrierType == BarrierType.UpIn;
            var sign = (int)type;
            return monitoringTimes == null
                ? Continuous(sign, strike, isUp, isIn, barrier, rebate, maturity)
                : Discrete(sign, strike, isUp, isIn, barrier, rebate, maturity, monitoringTimes);
        }

        private PdeResult Continuous(int sign, double strike, bool isUp, bool isIn, double barrier, double rebate, double maturity)
        {
            var spot = _market.Spot;
            var breached = isUp ? spot >= barrier : spot <= barrier;
            if (breached)
            {
                if (!isIn) return PdeResult.Constant(spot, rebate);
                return new FdBlackScholesVanillaEngine(_market, _options).European((OptionType)sign, strike, maturity);
            }

            var lnH = Math.Log(barrier);
            FdmSetup.Bounds(_market, _options, maturity, strike, out var lo, out var hi);
            if (isUp) hi = lnH;
            else lo = lnH;
            var grid = PdeGrid.Create(lo, hi, _options.SpaceNodes, FdmSetup.Pins(spot, strike, lo, hi), _options.Density);
            var times = TimeGrid.Create(maturity, _options.TimeSteps, FdmSetup.DividendTimes(_market, maturity),
                _options.DampingSteps, _options.Scheme);
            var levels = times.Levels.Length;
            var barrierNode = isUp ? grid.Size - 1 : 0;
            var payoff = FdmSetup.Payoff(grid, sign, strike);

            DirichletBoundary boundary;
            double[] terminal;
            Func<int, double, double>? beyond = null;
            if (!isIn)
            {
                boundary = DirichletBoundary.Constant(levels, rebate);
                terminal = payoff;
                terminal[barrierNode] = rebate;
            }
            else
            {
                boundary = RecordVanillaAtBarrier(sign, strike, lnH, maturity, times, out beyond);
                terminal = new double[grid.Size];
                for (var i = 0; i < terminal.Length; i++) terminal[i] = rebate;
                terminal[barrierNode] = boundary.AfterStep[times.Top];
            }

            var conditions = FdmSetup.Conditions(_market, times, maturity, !isUp, isUp);
            conditions.BeyondBoundary = beyond;
            var values = FdmSolver.Roll(_market, grid, times, terminal,
                isUp ? null : boundary, isUp ? boundary : null, conditions);
            return PdeResult.FromSolution(grid, values, _market, double.NaN);
        }

        // Rolls the vanilla option on a grid with a node on the barrier and records its value there on every time level, and
        // its whole solution on each dividend level: a dividend that carries the stock through the barrier activates a
        // knock-in, whose value is then the vanilla value at the stock after the dividend, not at the barrier.
        private DirichletBoundary RecordVanillaAtBarrier(int sign, double strike, double lnH, double maturity, TimeGrid times,
            out Func<int, double, double>? beyond)
        {
            FdmSetup.Bounds(_market, _options, maturity, strike, out var lo, out var hi);
            var margin = 0.1 * (hi - lo);
            if (lnH <= lo) lo = lnH - margin;
            if (lnH >= hi) hi = lnH + margin;
            var grid = PdeGrid.Create(lo, hi, _options.SpaceNodes, FdmSetup.Pins(_market.Spot, strike, lo, hi, lnH), _options.Density);
            var node = FdmSetup.NearestNode(grid, lnH);
            var levels = times.Levels.Length;
            var afterStep = new double[levels];
            var afterConditions = new double[levels];
            var conditions = FdmSetup.Conditions(_market, times, maturity, false, false);
            var snapshots = new Dictionary<int, double[]>();
            foreach (var level in conditions.DividendLevels) snapshots[level] = Array.Empty<double>();
            FdmSolver.Roll(_market, grid, times, FdmSetup.Payoff(grid, sign, strike), null, null, conditions,
                (level, v) =>
                {
                    afterStep[level] = v[node];
                    if (snapshots.ContainsKey(level)) snapshots[level] = (double[])v.Clone();
                },
                (level, v) => afterConditions[level] = v[node]);

            var dividendLevels = conditions.DividendLevels;
            beyond = snapshots.Count == 0 ? (Func<int, double, double>?)null : (dividend, stock) =>
            {
                var values = snapshots[dividendLevels[dividend]];
                var n = grid.Size;
                if (stock <= grid.S[0]) return values[0] + (values[1] - values[0]) / (grid.S[1] - grid.S[0]) * (stock - grid.S[0]);
                if (stock >= grid.S[n - 1])
                    return values[n - 1] + (values[n - 1] - values[n - 2]) / (grid.S[n - 1] - grid.S[n - 2]) * (stock - grid.S[n - 1]);
                FdmKernels.InterpolateCubic(grid.X, values, n, Math.Log(stock), out var value, out _, out _);
                return value;
            };
            return new DirichletBoundary { AfterStep = afterStep, AfterConditions = afterConditions };
        }

        private PdeResult Discrete(int sign, double strike, bool isUp, bool isIn, double barrier, double rebate,
            double maturity, IReadOnlyList<double> monitoringTimes)
        {
            var monitoring = new List<double>();
            foreach (var t in monitoringTimes)
            {
                if (!(t > 0.0) || !(t <= maturity))
                    throw new ArgumentOutOfRangeException(nameof(monitoringTimes), t, "Monitoring times must lie in (0, maturity].");
                monitoring.Add(t);
            }
            var lnH = Math.Log(barrier);
            var spot = _market.Spot;

            FdmSetup.Bounds(_market, _options, maturity, strike, out var lo, out var hi);
            var barrierInside = lnH > lo && lnH < hi;
            var grid = PdeGrid.Create(lo, hi, _options.SpaceNodes,
                barrierInside ? FdmSetup.Pins(spot, strike, lo, hi, lnH) : FdmSetup.Pins(spot, strike, lo, hi), _options.Density);
            var events = new List<double>(FdmSetup.DividendTimes(_market, maturity));
            events.AddRange(monitoring);
            var times = TimeGrid.Create(maturity, _options.TimeSteps, events, _options.DampingSteps, _options.Scheme);
            var node = barrierInside ? FdmSetup.NearestNode(grid, lnH) : -1;

            var monitorAt = new bool[times.Levels.Length];
            foreach (var t in monitoring) monitorAt[times.LevelOf(t)] = true;

            double[] Roll(double[] terminalPayoff, double knockOutRebate, bool monitored)
            {
                var terminal = (double[])terminalPayoff.Clone();
                var conditions = FdmSetup.Conditions(_market, times, maturity, false, false);
                if (monitored && node >= 0)
                {
                    conditions.MonitorAt = monitorAt;
                    conditions.BarrierIndex = node;
                    conditions.BarrierIsUp = isUp;
                    conditions.KnockOutRebate = knockOutRebate;
                    if (monitorAt[times.Top]) FdmKernels.ApplyKnockOut(terminal, grid.Size, node, isUp, knockOutRebate);
                }
                return FdmSolver.Roll(_market, grid, times, terminal, null, null, conditions);
            }

            var payoff = FdmSetup.Payoff(grid, sign, strike);
            double[] result;
            if (!isIn)
            {
                result = Roll(payoff, rebate, true);
            }
            else
            {
                // knock-in = vanilla - knock-out (no rebate) + rebate paid at expiry on the paths that never hit.
                var vanilla = Roll(payoff, 0.0, false);
                result = vanilla;
                var knockOut = Roll(payoff, 0.0, true);
                for (var i = 0; i < result.Length; i++) result[i] -= knockOut[i];
                if (rebate != 0.0)
                {
                    var constant = new double[grid.Size];
                    for (var i = 0; i < constant.Length; i++) constant[i] = rebate;
                    var survival = Roll(constant, 0.0, true);
                    for (var i = 0; i < result.Length; i++) result[i] += survival[i];
                }
            }
            return PdeResult.FromSolution(grid, result, _market, double.NaN);
        }
    }
}
