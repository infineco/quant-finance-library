using InFine.QuantFinance.Models.Concepts;
using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.Scheduling;

namespace InFine.QuantFinance.Models.Diffusion
{
    /// <summary>
    /// Dupire local-volatility diffusion of a spot: the log-Euler scheme of
    /// <see cref="EquityDiffusion{Volatility, Rate, LogSpot, Brownian, Schedule}"/> with the volatility of a
    /// <see cref="LocalVolatilityGrid"/> and a deterministic drift (a <see cref="ConstantRate"/>, or the step forwards of a
    /// <see cref="CurveRate"/>; with a dividend yield <c>q</c>, pass <c>r - q</c> as the drift and discount with <c>r</c>).
    /// This class is the <see cref="ISimulatable"/> holder that makes the combination available on a device, the way
    /// <see cref="BlackScholesMerton{LogSpot, Brownian, Schedule}"/> does for the constant volatility.
    /// <para>
    /// Step <c>i</c> over <c>[t_i, t_{i+1}]</c> is <c>ln S_{i+1} = ln S_i + (r_i - sigma^2 / 2) dt + sigma sqrt(dt) Z_i</c> with
    /// <c>sigma = volatility[ln S_i, path, i]</c>: the volatility is frozen at the start of the step, as in any Euler
    /// scheme. Given <c>ln S_i</c> the step is exactly log-normal with unit mean growth, so the discounted spot is a
    /// martingale on the grid, whatever the grid and the volatility table; the discretisation error is that of
    /// freezing <c>sigma</c> over a step (see <see cref="LocalVolatilityGrid"/> for the time at which the table row is
    /// evaluated).
    /// </para>
    /// </summary>
    /// <typeparam name="Rate">Drift (deterministic).</typeparam>
    /// <typeparam name="LogSpot">Log-spot storage, whose column 0 holds <c>ln S_0</c> for every path.</typeparam>
    /// <typeparam name="Brownian">Source of the standard normal draws.</typeparam>
    /// <typeparam name="Schedule">Simulation schedule.</typeparam>
    [HybridRegisterTemplate(Specialize = typeof(LocalVolatilityDiffusion<ConstantRate, ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>))]
    [HybridRegisterTemplate(Specialize = typeof(LocalVolatilityDiffusion<CurveRate, ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>))]
    public class LocalVolatilityDiffusion<Rate, LogSpot, Brownian, Schedule> : ISimulatable
        where Rate : IRate
        where LogSpot : ILogSpot
        where Brownian : IBrownian
        where Schedule : ISchedule
    {
        EquityDiffusion<LocalVolatilityGrid, Rate, LogSpot, Brownian, Schedule> _inner = new EquityDiffusion<LocalVolatilityGrid, Rate, LogSpot, Brownian, Schedule>();

        LocalVolatilityGrid _volatility;
        Rate _rate;
        LogSpot _logSpot;
        Brownian _brownian;
        Schedule _schedule;

        /// <summary>Creates the diffusion.</summary>
        /// <param name="volatility">The local volatility table; it needs one row per schedule step.</param>
        /// <param name="rate">The drift.</param>
        /// <param name="logSpot">The log-spot storage, with column 0 already filled.</param>
        /// <param name="brownian">The standard normal draws, one column per step.</param>
        /// <param name="schedule">The simulation schedule.</param>
        public LocalVolatilityDiffusion(LocalVolatilityGrid volatility, Rate rate, LogSpot logSpot, Brownian brownian, Schedule schedule)
        {
            _volatility = volatility; _rate = rate; _logSpot = logSpot; _brownian = brownian; _schedule = schedule;
        }

        /// <summary>Diffuses the paths [<paramref name="simFrom"/>, <paramref name="simTo"/>) over the whole schedule.</summary>
        /// <param name="simFrom">Start simulation (inclusive).</param>
        /// <param name="simTo">End simulation (exclusive).</param>
        [Kernel]
        public void Simulate(int simFrom, int simTo)
        {
            _inner.Diffusion(simFrom, simTo, 0, _schedule.PilarCount, _volatility, _rate, _logSpot, _brownian, _schedule);
        }
    }
}
