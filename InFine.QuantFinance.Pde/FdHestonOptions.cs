using System;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// The alternating-direction-implicit (ADI) scheme of the Heston engine. All of them split the operator into the mixed
    /// derivative <c>F0</c> (always explicit), the spot direction <c>F1</c> and the variance direction <c>F2</c> (implicit,
    /// one tridiagonal system per grid line), see <see cref="FdHestonVanillaEngine"/>. In 't Hout and Welfert (2007) and
    /// Haentjens and In 't Hout (2012) give the stability and order results quoted below.
    /// </summary>
    public enum HestonAdiScheme
    {
        /// <summary>
        /// Modified Craig-Sneyd, <c>theta = 1/3</c> by default: second order in time and unconditionally stable for
        /// <c>theta &gt;= 1/3</c> with a mixed derivative, the default (QuantLib's <c>FdmSchemeDesc::ModifiedCraigSneyd</c>).
        /// </summary>
        ModifiedCraigSneyd = 0,

        /// <summary>
        /// Hundsdorfer-Verwer, <c>theta = 1/2 + sqrt(3)/6</c> by default: second order and unconditionally stable for
        /// <c>theta &gt;= 1/2 + sqrt(3)/6</c> (QuantLib's <c>FdmSchemeDesc::HundsdorferVerwer</c>).
        /// </summary>
        HundsdorferVerwer = 1,

        /// <summary>
        /// Craig-Sneyd, <c>theta = 1/2</c> by default: second order for <c>theta = 1/2</c>, stable for
        /// <c>theta &gt;= 1/2</c> (QuantLib's <c>FdmSchemeDesc::CraigSneyd</c>).
        /// </summary>
        CraigSneyd = 2,

        /// <summary>
        /// Douglas, <c>theta = 1/2</c> by default: the simplest, one predictor and two implicit corrections with the mixed term
        /// treated explicitly; only first order with a non-zero correlation (second order without it).
        /// </summary>
        Douglas = 3,
    }

    /// <summary>Grid sizes, scheme and domain of <see cref="FdHestonVanillaEngine"/>, with their defaults.</summary>
    public sealed class FdHestonOptions
    {
        /// <summary>
        /// Number of time steps from valuation to maturity (default 100); the grid hits every Bermudan exercise date
        /// exactly, see <see cref="PdeOptions.TimeSteps"/>.
        /// </summary>
        public int TimeSteps { get; set; } = 100;

        /// <summary>Number of grid nodes in <c>ln S</c> (default 200), at least 8.</summary>
        public int SpaceNodes { get; set; } = 200;

        /// <summary>Number of grid nodes in the variance <c>v</c>, from 0 to the upper bound (default 50), at least 8.</summary>
        public int VarianceNodes { get; set; } = 50;

        /// <summary>
        /// Rannacher-style start (default 2): the first <c>DampingSteps</c> steps after the payoff at maturity and after each
        /// exercise date are each replaced by two half-steps of the Douglas scheme with <c>theta = 1</c> (fully implicit in
        /// each direction), which damps the oscillations the second-order schemes leave behind the kink of the payoff.
        /// 0 disables it. QuantLib's default is 0 for Heston; its damping steps use implicit Euler on the whole 2D operator.
        /// </summary>
        public int DampingSteps { get; set; } = 2;

        /// <summary>The ADI scheme (default modified Craig-Sneyd).</summary>
        public HestonAdiScheme Scheme { get; set; } = HestonAdiScheme.ModifiedCraigSneyd;

        /// <summary>
        /// The implicitness <c>theta</c> of the scheme, or NaN (default) for its own default (see <see cref="HestonAdiScheme"/>).
        /// Must be at least 1/2 (at least 1/3 for the modified Craig-Sneyd scheme) and at most 1 when set.
        /// </summary>
        public double Theta { get; set; } = double.NaN;

        /// <summary>
        /// Half-width of the <c>ln S</c> domain in standard deviations of <c>ln S_T</c> around the forward (default 5), with the
        /// standard deviation taken from the expected average variance, see <see cref="PdeOptions.StandardDeviations"/>.
        /// </summary>
        public double StandardDeviations { get; set; } = 5.0;

        /// <summary>
        /// Concentration of the <c>ln S</c> grid around the strike and the spot, as a fraction of the domain width (default
        /// 0.1), see <see cref="PdeOptions.Density"/>.
        /// </summary>
        public double Density { get; set; } = 0.1;

        /// <summary>
        /// Upper bound of the variance axis in standard deviations above the mean of the variance process (default 6): the
        /// largest over time of <c>E[v_t] + n sd[v_t]</c> from the exact moments of the square-root process, at least twice
        /// <c>max(v0, theta)</c>. The variance is the heavy-tailed (gamma-like) direction, so the bound is generous.
        /// </summary>
        public double VarianceStandardDeviations { get; set; } = 6.0;

        /// <summary>
        /// Concentration of the variance grid around <c>v = 0</c> and the initial variance, as a fraction of the variance
        /// range (default 0.02), see <see cref="PdeGrid.Create"/>. The variance is more singular at 0 (the diffusion vanishes
        /// there, and the solution is not smooth there when the Feller condition is violated) than anywhere else, hence the
        /// nodes concentrate there: 0.02 halves the error of 0.1 on the tests' Feller-violated cases and costs nothing elsewhere.
        /// </summary>
        public double VarianceDensity { get; set; } = 0.02;

        internal void Validate()
        {
            if (TimeSteps < 1) throw new ArgumentOutOfRangeException(nameof(TimeSteps), TimeSteps, "At least one time step is needed.");
            if (SpaceNodes < 8) throw new ArgumentOutOfRangeException(nameof(SpaceNodes), SpaceNodes, "At least 8 space nodes are needed.");
            if (VarianceNodes < 8) throw new ArgumentOutOfRangeException(nameof(VarianceNodes), VarianceNodes, "At least 8 variance nodes are needed.");
            if (DampingSteps < 0) throw new ArgumentOutOfRangeException(nameof(DampingSteps), DampingSteps, "The number of damping steps cannot be negative.");
            if (Scheme < HestonAdiScheme.ModifiedCraigSneyd || Scheme > HestonAdiScheme.Douglas)
                throw new ArgumentOutOfRangeException(nameof(Scheme), Scheme, "Unknown scheme.");
            if (!double.IsNaN(Theta))
            {
                var minimum = Scheme == HestonAdiScheme.ModifiedCraigSneyd ? 1.0 / 3.0 : 0.5;
                if (!(Theta >= minimum - 1e-12) || !(Theta <= 1.0))
                    throw new ArgumentOutOfRangeException(nameof(Theta), Theta, $"Theta must lie in [{minimum:G6}, 1] for this scheme.");
            }
            if (!(StandardDeviations > 0.0) || !double.IsFinite(StandardDeviations))
                throw new ArgumentOutOfRangeException(nameof(StandardDeviations), StandardDeviations, "The domain width must be positive and finite.");
            if (!(Density > 0.0) || !double.IsFinite(Density))
                throw new ArgumentOutOfRangeException(nameof(Density), Density, "The density must be positive and finite.");
            if (!(VarianceStandardDeviations > 0.0) || !double.IsFinite(VarianceStandardDeviations))
                throw new ArgumentOutOfRangeException(nameof(VarianceStandardDeviations), VarianceStandardDeviations, "The variance bound must be positive and finite.");
            if (!(VarianceDensity > 0.0) || !double.IsFinite(VarianceDensity))
                throw new ArgumentOutOfRangeException(nameof(VarianceDensity), VarianceDensity, "The density must be positive and finite.");
        }

        internal FdHestonOptions Copy() => new FdHestonOptions
        {
            TimeSteps = TimeSteps,
            SpaceNodes = SpaceNodes,
            VarianceNodes = VarianceNodes,
            DampingSteps = DampingSteps,
            Scheme = Scheme,
            Theta = Theta,
            StandardDeviations = StandardDeviations,
            Density = Density,
            VarianceStandardDeviations = VarianceStandardDeviations,
            VarianceDensity = VarianceDensity,
        };

        internal double EffectiveTheta => !double.IsNaN(Theta) ? Theta : Scheme switch
        {
            HestonAdiScheme.ModifiedCraigSneyd => 1.0 / 3.0,
            HestonAdiScheme.HundsdorferVerwer => 0.5 + Math.Sqrt(3.0) / 6.0,
            _ => 0.5,
        };
    }
}
