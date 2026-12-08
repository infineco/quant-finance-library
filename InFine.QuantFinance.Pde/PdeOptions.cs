using System;

namespace InFine.QuantFinance.Pde
{
    /// <summary>The time-stepping scheme of the finite-difference engines.</summary>
    public enum PdeScheme
    {
        /// <summary>
        /// Crank-Nicolson (theta = 1/2), second order in time, started by fully implicit half-steps after the payoff and after
        /// each discontinuity (Rannacher), see <see cref="PdeOptions.DampingSteps"/>. The default.
        /// </summary>
        CrankNicolson = 0,

        /// <summary>Fully implicit Euler (theta = 1) everywhere: first order in time, unconditionally smooth and monotone.</summary>
        ImplicitEuler = 1,
    }

    /// <summary>Grid sizes and scheme of the finite-difference engines, with their defaults.</summary>
    public sealed class PdeOptions
    {
        /// <summary>
        /// Number of time steps from valuation to maturity (default 100). The time grid hits every event time exactly
        /// (dividends, exercise and monitoring dates): each interval between events gets a number of equal steps
        /// proportional to its length, at least one, so the total is about this value.
        /// </summary>
        public int TimeSteps { get; set; } = 100;

        /// <summary>Number of grid nodes in <c>ln S</c> (default 200), at least 8.</summary>
        public int SpaceNodes { get; set; } = 200;

        /// <summary>
        /// Rannacher start (default 2): with Crank-Nicolson, the first <c>DampingSteps</c> steps after the payoff at maturity
        /// and after each event time (dividend, exercise or monitoring date) are each replaced by two fully implicit
        /// half-steps, which damps the oscillations that Crank-Nicolson leaves behind a kink or a jump and restores second
        /// order (Giles and Carter, 2006). 0 disables it. Ignored with <see cref="PdeScheme.ImplicitEuler"/>.
        /// </summary>
        public int DampingSteps { get; set; } = 2;

        /// <summary>Time-stepping scheme (default Crank-Nicolson).</summary>
        public PdeScheme Scheme { get; set; } = PdeScheme.CrankNicolson;

        /// <summary>
        /// Half-width of the default spatial domain in standard deviations of <c>ln S</c> at maturity (default 5), around
        /// the forward. With <c>W = n sigma sqrt(T)</c> and <c>sigma</c> the root-mean-square volatility along time at the
        /// spot and at the strike (the larger of the two), the domain is <c>[ln F - W, ln F + W]</c>, widened if necessary so
        /// that <c>ln S0</c> lies at least <c>W / 2</c> inside each end (a large drift or dividend can move the forward far
        /// from the spot). A wider domain costs resolution; five standard deviations leave a tail mass of about 3e-7, where
        /// the linear (zero-gamma) closure of the free boundaries is accurate. QuantLib's <c>FdmBlackScholesMesher</c> uses
        /// about 3.7 (eps = 1e-4). <c>F</c> is the forward of the stock including the discrete dividends.
        /// </summary>
        public double StandardDeviations { get; set; } = 5.0;

        /// <summary>
        /// Lower end of the spot domain, or NaN (default) for the automatic bound. When set it replaces the automatic lower bound.
        /// Ignored by a down barrier engine, whose lower end is the barrier.
        /// </summary>
        public double MinSpot { get; set; } = double.NaN;

        /// <summary>
        /// Upper end of the spot domain, or NaN (default) for the automatic bound. Ignored by an up barrier engine, whose upper
        /// end is the barrier.
        /// </summary>
        public double MaxSpot { get; set; } = double.NaN;

        /// <summary>
        /// Concentration of the grid around the strike, the barrier and the spot, as a fraction of the width of the log-spot
        /// domain (default 0.1; QuantLib's convention, see <see cref="PdeGrid.Create"/>). Smaller is more concentrated, a large
        /// value (say 10) is practically uniform.
        /// </summary>
        public double Density { get; set; } = 0.1;

        internal void Validate()
        {
            if (TimeSteps < 1) throw new ArgumentOutOfRangeException(nameof(TimeSteps), TimeSteps, "At least one time step is needed.");
            if (SpaceNodes < 8) throw new ArgumentOutOfRangeException(nameof(SpaceNodes), SpaceNodes, "At least 8 space nodes are needed.");
            if (DampingSteps < 0) throw new ArgumentOutOfRangeException(nameof(DampingSteps), DampingSteps, "The number of damping steps cannot be negative.");
            if (!(StandardDeviations > 0.0) || !double.IsFinite(StandardDeviations))
                throw new ArgumentOutOfRangeException(nameof(StandardDeviations), StandardDeviations, "The domain width must be positive and finite.");
            if (!(Density > 0.0) || !double.IsFinite(Density))
                throw new ArgumentOutOfRangeException(nameof(Density), Density, "The density must be positive and finite.");
            if (!double.IsNaN(MinSpot) && !(MinSpot > 0.0))
                throw new ArgumentOutOfRangeException(nameof(MinSpot), MinSpot, "The lower spot bound must be positive or NaN.");
            if (!double.IsNaN(MaxSpot) && !(MaxSpot > 0.0))
                throw new ArgumentOutOfRangeException(nameof(MaxSpot), MaxSpot, "The upper spot bound must be positive or NaN.");
            if (!double.IsNaN(MinSpot) && !double.IsNaN(MaxSpot) && !(MaxSpot > MinSpot))
                throw new ArgumentOutOfRangeException(nameof(MaxSpot), MaxSpot, "The upper spot bound must exceed the lower one.");
        }
    }
}
