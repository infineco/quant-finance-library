using Hybridizer.Runtime.CUDAImports;
using System;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>
    /// Kernel-compatible Bachelier (normal) formulas for a European option on a forward F, their analytic
    /// sensitivities and the normal implied volatility. No allocation, no exceptions, only <c>Math.*</c> and
    /// <see cref="NormalDistribution"/> calls.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The forward is Gaussian, <c>dF = sigma dW</c>, so the volatility sigma is in the unit of the forward (a rate of
    /// 0.01 per square-root-year is 100 basis points). With v = sigma sqrt(T), d = (F - K) / v and the option sign s
    /// (+1 call, -1 put), the undiscounted price is <c>s (F - K) Phi(s d) + v phi(d)</c> and the price is DF times
    /// that. Unlike Black-76 the forward and the strike may be zero or negative.
    /// </para>
    /// <para>
    /// The price is evaluated as the intrinsic value <c>max(s (F - K), 0)</c> plus the time value of the
    /// out-of-the-money option <c>|F - K| (-phiTilde(x))</c>, with <c>x = -|F - K| / v</c> and Jäckel's
    /// <c>phiTilde(x) = Phi(x) + phi(x) / x</c> (see <see cref="PhiTilde"/>), which keeps full relative accuracy in the far
    /// wings where <c>s (F - K) Phi(s d) + v phi(d)</c> loses digits to cancellation. The time value at the money
    /// is <c>v / sqrt(2 pi)</c>.
    /// </para>
    /// <para>
    /// Degenerate inputs (v = 0, that is sigma = 0 or T = 0) return the intrinsic value, never NaN; a NaN input gives
    /// NaN. In that limit delta is a step function (0.5 exactly at F = K), gamma is 0 away from F = K and +Infinity
    /// at F = K, vanna and volga are 0, and vega is 0 unless F = K with T &gt; 0 and sigma = 0, where it takes its
    /// limit phi(0) sqrt(T). The volatility-decay part of theta, vega sigma / (2 T), is dropped at T = 0.
    /// v = +Infinity is not supported.
    /// </para>
    /// <para>
    /// Implied volatility (<see cref="ImpliedVolatility"/>, <see cref="StandardDeviation"/>) is Jäckel's "Implied
    /// Normal Volatility" (Wilmott, 2017): a rational initial guess for the root of
    /// <c>phiTilde(x) = -(time value) / |F - K|</c> followed by one Householder step, which reaches double precision
    /// (a few ulps of x) for any price that carries information on the volatility; see the remarks of
    /// <see cref="StandardDeviation"/> for the limits.
    /// </para>
    /// </remarks>
    // Not static so that a HybRunner can wrap an instance to reach the [EntryPoint] array kernels
    // (runner.Wrap(new BachelierKernels()).<EntryPoint>(...), as for Black76Kernels); it has no state.
    public sealed class BachelierKernels
    {
        const double InvSqrtTwoPi = 0.39894228040143267794;
        const double SqrtTwoPi = 2.5066282746310005024;

        // phiTilde is evaluated by Mills' ratio continued fraction below this abscissa: |x| beyond 4 the direct difference
        // Phi(x) + phi(x)/x loses about x^2 digits to cancellation. 60 terms converge to machine precision for |x| >= 4.
        const double ContinuedFractionBelow = -4.0;
        const int ContinuedFractionTerms = 60;

        /// <summary>
        /// Jäckel's <c>phiTilde(x) = Phi(x) + phi(x) / x</c> for <c>x &lt; 0</c>, negative and decreasing to -Infinity at
        /// 0 and to 0 as x goes to -Infinity. The undiscounted Bachelier price of an out-of-the-money option is
        /// <c>-|F - K| phiTilde(-|F - K| / v)</c>. Evaluated to full relative accuracy: directly for
        /// <c>x &gt; -4</c>, by the continued fraction of Mills' ratio beyond (<c>phiTilde(x) = -phi(x) K / (t (t + K))</c>
        /// with <c>t = -x</c> and <c>K = 1 / (t + 2 / (t + 3 / (t + ...)))</c>).
        /// </summary>
        /// <returns>phiTilde(x); -Infinity at x = 0 and NaN for x &gt; 0 or NaN. It underflows to 0 below x = -38.5.</returns>
        [Kernel]
        public static double PhiTilde(double x)
        {
            if (!(x < 0.0))
            {
                return x == 0.0 ? double.NegativeInfinity : double.NaN;
            }

            if (x > ContinuedFractionBelow)
            {
                return NormalDistribution.Cdf(x) + NormalDistribution.Pdf(x) / x;
            }

            double t = -x;
            double d = t;
            for (int k = ContinuedFractionTerms; k > 1; --k)
            {
                d = t + k / d;
            }

            double m = 1.0 / d;
            return -NormalDistribution.Pdf(x) * m / (t * (t + m));
        }

        /// <summary>
        /// d = (F - K) / v and the probability Phi(s d), with the degenerate limits described on the class.
        /// </summary>
        [Kernel]
        public static void Terms(int sign, double forward, double strike, double stdDev, out double d, out double n)
        {
            if (double.IsNaN(stdDev) || double.IsNaN(forward) || double.IsNaN(strike))
            {
                d = double.NaN;
                n = double.NaN;
                return;
            }

            if (stdDev > 0.0)
            {
                d = (forward - strike) / stdDev;
            }
            else
            {
                d = forward > strike ? double.PositiveInfinity
                  : (forward < strike ? double.NegativeInfinity : 0.0);
            }

            n = NormalDistribution.Cdf(sign * d);
        }

        /// <summary>
        /// Undiscounted Bachelier price of a call (sign = +1) or put (sign = -1) as a function of the forward, the strike
        /// and the total standard deviation v = sigma sqrt(T).
        /// </summary>
        [Kernel]
        public static double NormalisedPrice(int sign, double forward, double strike, double stdDev)
        {
            if (double.IsNaN(stdDev) || double.IsNaN(forward) || double.IsNaN(strike))
            {
                return double.NaN;
            }

            double intrinsic = Math.Max(sign * (forward - strike), 0.0);
            if (!(stdDev > 0.0))
            {
                return intrinsic;
            }

            double distance = Math.Abs(forward - strike);
            double x = -distance / stdDev;
            double timeValue = x < 0.0 ? distance * -PhiTilde(x) : 0.0;
            if (!(timeValue < double.PositiveInfinity) || x == 0.0)
            {
                // At the money (or so close that x underflows): v phi(0).
                timeValue = stdDev * InvSqrtTwoPi;
            }

            return intrinsic + timeValue;
        }

        /// <summary>
        /// Derivative of <see cref="NormalisedPrice"/> with respect to the standard deviation v: phi(d). Identical for
        /// calls and puts (the vega is DF sqrt(T) times this).
        /// </summary>
        [Kernel]
        public static double NormalisedVega(double forward, double strike, double stdDev)
        {
            double d, n;
            Terms(1, forward, strike, stdDev, out d, out n);
            return NormalDistribution.Pdf(d);
        }

        /// <summary>
        /// Bachelier price: discountFactor times <see cref="NormalisedPrice"/> with v = sigma sqrt(maturity).
        /// </summary>
        /// <param name="sign">+1 for a call, -1 for a put.</param>
        /// <param name="forward">forward of the underlying for the option expiry (any sign).</param>
        /// <param name="strike">strike (any sign).</param>
        /// <param name="discountFactor">discount factor from the payment date (the expiry) to the valuation date.</param>
        /// <param name="maturity">time to expiry in years.</param>
        /// <param name="sigma">normal volatility of the forward, in forward units per square-root year.</param>
        [Kernel]
        public static double Price(int sign, double forward, double strike, double discountFactor,
            double maturity, double sigma)
        {
            return discountFactor * NormalisedPrice(sign, forward, strike, sigma * Black76Kernels.SqrtMaturity(maturity));
        }

        /// <summary>
        /// Bachelier price and analytic Greeks. The discount factor is exp(-rate * maturity).
        /// </summary>
        /// <param name="sign">+1 for a call, -1 for a put.</param>
        /// <param name="forward">forward of the underlying for the option expiry (any sign).</param>
        /// <param name="strike">strike (any sign).</param>
        /// <param name="rate">continuously compounded discount rate; DF = exp(-rate * maturity).</param>
        /// <param name="maturity">time to expiry in years.</param>
        /// <param name="sigma">normal volatility of the forward.</param>
        /// <param name="price">DF * Bachelier price.</param>
        /// <param name="delta">dV/dF.</param>
        /// <param name="gamma">d2V/dF2.</param>
        /// <param name="vega">dV/dsigma, in price units per unit of normal volatility.</param>
        /// <param name="theta">dV/dt = -dV/dT per year at fixed F and K: rate * price - vega * sigma / (2 sqrt(T)).</param>
        /// <param name="rho">dV/drate at fixed F: -maturity * price (the forward does not move with the rate).</param>
        /// <param name="vanna">d2V/(dF dsigma).</param>
        /// <param name="volga">d2V/dsigma2.</param>
        /// <param name="dualDelta">dV/dK.</param>
        [Kernel]
        public static void Greeks(int sign, double forward, double strike, double rate, double maturity, double sigma,
            out double price, out double delta, out double gamma, out double vega, out double theta,
            out double rho, out double vanna, out double volga, out double dualDelta)
        {
            double sqrtT = Black76Kernels.SqrtMaturity(maturity);
            double v = sigma * sqrtT;
            double df = Math.Exp(-rate * maturity);

            double d, n;
            Terms(sign, forward, strike, v, out d, out n);
            double pdf = NormalDistribution.Pdf(d); // exp(-inf) = 0 in the degenerate limits

            price = df * NormalisedPrice(sign, forward, strike, v);
            delta = df * sign * n;
            dualDelta = -df * sign * n;
            vega = df * pdf * sqrtT;
            rho = -maturity * price;

            // vega * sigma / (2 sqrt(T)); at expiry (sqrt(T) = 0) the term is dropped, see the class remarks.
            double volTime = sqrtT > 0.0 ? 0.5 * df * pdf * sigma / sqrtT : 0.0;
            theta = rate * price - volTime;

            if (v > 0.0)
            {
                gamma = df * pdf / v;
                vanna = -df * pdf * d / sigma;
                volga = vega * d * d / sigma;
            }
            else
            {
                gamma = forward == strike ? double.PositiveInfinity : 0.0;
                vanna = 0.0;
                volga = 0.0;
            }
        }

        /// <summary>
        /// Implied total standard deviation <c>v = sigma sqrt(T)</c> from a discounted Bachelier price.
        /// </summary>
        /// <remarks>
        /// Returns NaN for a non-finite forward or strike, a non-positive or non-finite discount factor, a NaN or
        /// negative price or a sign other than +1 / -1; NaN for a price below the discounted intrinsic value; 0 for a
        /// price exactly equal to it. There is no upper bound on a Bachelier price, so the result is always finite
        /// otherwise. Accuracy: relative error of a few 1e-15 on v when the time value (price minus intrinsic value)
        /// is known to full precision, whatever the moneyness up to <c>|F - K| / v = 38</c>; beyond, the time value
        /// is below <c>1e-322 |F - K|</c> and the root is only known to the accuracy of the initial guess
        /// (1e-4 relative), and 0 is returned when the time value over <c>|F - K|</c> underflows. As for any implied volatility, a deep
        /// in-the-money price carries the time value as a small difference <c>price - intrinsic</c> and the
        /// volatility cannot be more precise than that difference.
        /// </remarks>
        [Kernel]
        public static double StandardDeviation(int sign, double price, double forward, double strike, double discountFactor)
        {
            if (!(forward > double.NegativeInfinity && forward < double.PositiveInfinity
                && strike > double.NegativeInfinity && strike < double.PositiveInfinity
                && discountFactor > 0.0 && discountFactor < double.PositiveInfinity
                && price >= 0.0 && (sign == 1 || sign == -1)))
            {
                return double.NaN;
            }

            double undiscounted = price / discountFactor;
            double intrinsic = Math.Max(sign * (forward - strike), 0.0);
            if (undiscounted < intrinsic)
            {
                return double.NaN;
            }

            double timeValue = undiscounted - intrinsic;
            if (timeValue == 0.0)
            {
                return 0.0;
            }

            if (!(timeValue < double.PositiveInfinity))
            {
                return double.PositiveInfinity;
            }

            double distance = Math.Abs(forward - strike);
            if (distance == 0.0)
            {
                return timeValue * SqrtTwoPi;
            }

            double ratio = timeValue / distance;
            if (ratio == 0.0)
            {
                return 0.0; // the time value underflows relative to |F - K|: nothing is left to invert
            }

            return -distance / ImpliedAbscissa(-ratio);
        }

        /// <summary>
        /// Normal implied volatility from a discounted Bachelier price: <c>v / sqrt(maturity)</c> with
        /// <see cref="StandardDeviation"/>; NaN for a non-positive or non-finite maturity.
        /// </summary>
        /// <param name="sign">+1 for a call, -1 for a put.</param>
        /// <param name="price">discounted option price.</param>
        /// <param name="forward">forward of the underlying for the expiry (any sign).</param>
        /// <param name="strike">strike (any sign).</param>
        /// <param name="discountFactor">discount factor from the payment date to the valuation date, positive.</param>
        /// <param name="maturity">time to expiry in years, positive.</param>
        [Kernel]
        public static double ImpliedVolatility(int sign, double price, double forward, double strike,
            double discountFactor, double maturity)
        {
            if (!(maturity > 0.0 && maturity < double.PositiveInfinity))
            {
                return double.NaN;
            }

            return StandardDeviation(sign, price, forward, strike, discountFactor) / Math.Sqrt(maturity);
        }

        /// <summary>
        /// Solves <c>phiTilde(x) = phiTildeStar</c> for <c>x &lt; 0</c>, <c>phiTildeStar &lt; 0</c>: Jäckel's rational initial
        /// guess (relative error below about 5e-4) and one Householder step of order 4 on <c>phiTilde</c>.
        /// </summary>
        static double ImpliedAbscissa(double phiTildeStar)
        {
            double xBar;
            if (phiTildeStar < -0.001882039271)
            {
                double g = 1.0 / (phiTildeStar - 0.5);
                double g2 = g * g;
                double xi = (0.032114372355 - g2 * (0.016969777977 - g2 * (2.6207332461e-3 - 9.6066952861e-5 * g2)))
                          / (1.0 - g2 * (0.6635646938 - g2 * (0.14528712196 - 0.010472855461 * g2)));
                xBar = g * (InvSqrtTwoPi + xi * g2);
            }
            else
            {
                double h = Math.Sqrt(-Math.Log(-phiTildeStar));
                xBar = (9.4883409779 - h * (9.6320903635 - h * (0.58556997323 + 2.1464093351 * h)))
                     / (1.0 - h * (0.65174820867 + h * (1.5120247828 + 6.6437847132e-5 * h)));
            }

            double pdf = NormalDistribution.Pdf(xBar);
            if (!(pdf > 0.0))
            {
                // phi(x) underflowed (x below -38.5): the initial guess is all there is.
                return xBar;
            }

            double q = (PhiTilde(xBar) - phiTildeStar) / pdf;
            double x2 = xBar * xBar;
            return xBar + 3.0 * q * x2 * (2.0 - q * xBar * (2.0 + x2))
                / (6.0 + q * xBar * (-12.0 + xBar * (6.0 * q + xBar * (-6.0 + q * xBar * (3.0 + x2)))));
        }

        /// <summary>
        /// Evaluates one option of a batch: reads element <paramref name="index"/> of the input arrays and writes
        /// the Bachelier price to <paramref name="price"/>.
        /// </summary>
        [Kernel]
        public static void PriceAt(int index, double[] price, int[] sign, double[] forward, double[] strike,
            double[] discountFactor, double[] maturity, double[] sigma)
        {
            price[index] = Price(sign[index], forward[index], strike[index], discountFactor[index],
                maturity[index], sigma[index]);
        }

        /// <summary>
        /// Evaluates a batch of Bachelier prices, one option per array element.
        /// </summary>
        [EntryPoint("BachelierKernels_Price_Array")]
        public static void PriceArray(int count, double[] price, int[] sign, double[] forward, double[] strike,
            double[] discountFactor, double[] maturity, double[] sigma)
        {
            for (int k = threadIdx.x + blockDim.x * blockIdx.x; k < count; k += blockDim.x * gridDim.x)
            {
                PriceAt(k, price, sign, forward, strike, discountFactor, maturity, sigma);
            }
        }

        /// <summary>
        /// Evaluates one option of a batch and writes its price and Greeks to the output arrays.
        /// </summary>
        [Kernel]
        public static void GreeksAt(int index, double[] price, double[] delta, double[] gamma, double[] vega,
            double[] theta, double[] rho, double[] vanna, double[] volga, double[] dualDelta,
            int[] sign, double[] forward, double[] strike, double[] rate, double[] maturity, double[] sigma)
        {
            double p, de, ga, ve, th, rh, va, vo, du;
            Greeks(sign[index], forward[index], strike[index], rate[index], maturity[index], sigma[index],
                out p, out de, out ga, out ve, out th, out rh, out va, out vo, out du);
            price[index] = p;
            delta[index] = de;
            gamma[index] = ga;
            vega[index] = ve;
            theta[index] = th;
            rho[index] = rh;
            vanna[index] = va;
            volga[index] = vo;
            dualDelta[index] = du;
        }

        /// <summary>
        /// Evaluates a batch of Bachelier prices and Greeks, one option per array element.
        /// </summary>
        [EntryPoint("BachelierKernels_Greeks_Array")]
        public static void GreeksArray(int count, double[] price, double[] delta, double[] gamma, double[] vega,
            double[] theta, double[] rho, double[] vanna, double[] volga, double[] dualDelta,
            int[] sign, double[] forward, double[] strike, double[] rate, double[] maturity, double[] sigma)
        {
            for (int k = threadIdx.x + blockDim.x * blockIdx.x; k < count; k += blockDim.x * gridDim.x)
            {
                GreeksAt(k, price, delta, gamma, vega, theta, rho, vanna, volga, dualDelta,
                    sign, forward, strike, rate, maturity, sigma);
            }
        }

        /// <summary>
        /// Evaluates one option of a batch: writes the normal implied volatility of element
        /// <paramref name="index"/> to <paramref name="volatility"/>.
        /// </summary>
        [Kernel]
        public static void ImpliedVolatilityAt(int index, double[] volatility, int[] sign, double[] price,
            double[] forward, double[] strike, double[] discountFactor, double[] maturity)
        {
            volatility[index] = ImpliedVolatility(sign[index], price[index], forward[index], strike[index],
                discountFactor[index], maturity[index]);
        }

        /// <summary>
        /// Evaluates a batch of normal implied volatilities, one option per array element.
        /// </summary>
        [EntryPoint("BachelierKernels_ImpliedVolatility_Array")]
        public static void ImpliedVolatilityArray(int count, double[] volatility, int[] sign, double[] price,
            double[] forward, double[] strike, double[] discountFactor, double[] maturity)
        {
            for (int k = threadIdx.x + blockDim.x * blockIdx.x; k < count; k += blockDim.x * gridDim.x)
            {
                ImpliedVolatilityAt(k, volatility, sign, price, forward, strike, discountFactor, maturity);
            }
        }
    }
}
