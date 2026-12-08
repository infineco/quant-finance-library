using System;
using InFine.QuantFinance.ClosedForm;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    /// <summary>
    /// Bachelier (normal) model: prices against QuantLib 1.44 and a 60-digit mpmath evaluation of the formula, against a
    /// numerical integration of the payoff over the Gaussian, Greeks against finite differences, put-call parity, degenerate
    /// inputs, and the normal implied volatility (Jäckel) on references, a wide grid and the far wings. Plain doubles only.
    /// </summary>
    public class BachelierTests
    {
        const double Eps = 2.220446049250313e-16;
        readonly ITestOutputHelper _output;

        public BachelierTests(ITestOutputHelper output) { _output = output; }

        // (sign, forward, strike, discount factor, maturity, normal sigma, QuantLib price, mpmath price, QuantLib implied vol).
        // QuantLib 1.44 (Python wheel): ql.bachelierBlackFormula(optionType, strike, forward, sigma sqrt(T), discount) and
        // ql.bachelierBlackFormulaImpliedVol(optionType, strike, forward, T, price, discount), evaluated on 48 seeded cases
        // (moneyness (F - K) / (sigma sqrt T) in {-5.5 ... 4}). The mpmath column is df (F-K) Phi(d) + v phi(d) at 60 digits from
        // the same double inputs. QuantLib's own price loses digits in the far out-of-the-money wing (up to 2.1e-8 relative at
        // x = -5.5, from the cancellation in s (F - K) Phi + v phi) and its implied volatility is then only good to 6e-10
        // (7e-9 for the deep in-the-money case), which bounds the tolerances used against it.
        static readonly (int Sign, double F, double K, double Df, double T, double Sigma, double QlPrice, double MpPrice, double QlIv)[] Table =
        {
            (1, 0.0, -0.009486832981, 0.9048374180359595, 2.5, 0.005, 0.008985362928924167, 0.008985362928924167, 0.005000000000000001),
            (-1, 0.03, 0.024, 0.9900498337491681, 0.25, 0.03, 0.0034221889831376633, 0.0034221889831376625, 0.030000000000000002),
            (1, -0.0125, -0.04096049894, 0.9048374180359595, 2.5, 0.015, 0.026956088784370346, 0.026956088784370343, 0.015000000000000005),
            (-1, 0.0125, -0.013, 1.005012520859401, 1.0, 0.0085, 3.2645939250339723e-06, 3.264593925034204e-06, 0.008499999999999959),
            (1, -0.005, -0.08715838363, 1.0, 30.0, 0.005, 0.08216884935698905, 0.08216884935698905, 0.005000000000000243),
            (-1, 0.0125, 0.1325, 0.9801986733067553, 1.0, 0.03, 0.11762405090999571, 0.11762405090999571, 0.02999999999994291),
            (1, 0.045, 0.045, 0.8187307530779818, 10.0, 0.015, 0.015493246424018352, 0.01549324642401835, 0.015000000000000001),
            (-1, 0.0, 0.00035, 1.0012507815756226, 0.25, 0.002, 0.0005988792061566073, 0.0005988792061566073, 0.0019999999999999996),
            (1, -0.0125, -0.0125, 0.9801986733067553, 1.0, 0.0085, 0.0033238628987913754, 0.003323862898791375, 0.0085),
            (-1, -0.0125, -0.05375, 1.0012507815756226, 0.25, 0.015, 2.4443085740841764e-11, 2.4443086242473517e-11, 0.014999999990696102),
            (1, -0.0125, -0.0145, 0.9801986733067553, 1.0, 0.005, 0.003089776557884736, 0.003089776557884736, 0.005),
            (-1, 0.03, 0.03, 0.9950124791926823, 0.25, 0.005, 0.0009923813686925295, 0.0009923813686925295, 0.004999999999999999),
            (1, 0.0125, 0.1220445115, 0.5488116360940264, 30.0, 0.005, 1.0739198844891483e-07, 1.0739198844906024e-07, 0.0049999999999996375),
            (-1, 0.045, 0.045, 1.0, 0.25, 0.015, 0.002992067103010745, 0.002992067103010745, 0.015),
            (1, -0.005, -0.005, 0.9607894391523232, 1.0, 0.03, 0.011498985895231241, 0.01149898589523124, 0.03),
            (-1, 0.03, 0.03830097886, 1.0125784515406344, 2.5, 0.015, 0.014364360977518987, 0.014364360977518986, 0.015000000000000001),
            (1, -0.0125, 0.0970445115, 1.161834242728283, 30.0, 0.005, 2.2734884133042087e-07, 2.2734884133072845e-07, 0.0049999999999996375),
            (-1, 0.0, -0.003794733192, 1.0, 2.5, 0.002, 0.00017741152660683253, 0.00017741152660683253, 0.0020000000000000005),
            (1, 0.0, 0.0, 0.30119421191220214, 30.0, 0.002, 0.0013162770541123782, 0.0013162770541123782, 0.002),
            (-1, -0.0125, 0.0025, 1.0, 0.25, 0.015, 0.015063680269626224, 0.015063680269626224, 0.015000000000000008),
            (1, 0.03, 0.02051316702, 0.951229424500714, 2.5, 0.002, 0.009025304215789537, 0.009025304215789535, 0.0020000000000002685),
            (-1, 0.045, 0.02602633404, 1.0512710963760241, 10.0, 0.005, 0.0009325380504285471, 0.0009325380504285458, 0.005000000000000003),
            (1, 0.0125, 0.0283113883, 0.951229424500714, 2.5, 0.005, 6.385117812273428e-05, 6.385117812273387e-05, 0.0050000000000000044),
            (-1, -0.0125, 0.04501086854, 1.0, 30.0, 0.03, 0.09828296460974492, 0.09828296460974492, 0.03),
            (1, 0.03, 0.0276, 0.9801986733067553, 1.0, 0.002, 0.0024624599114606545, 0.0024624599114606537, 0.002000000000000003),
            (-1, 0.045, 0.06, 1.0, 1.0, 0.015, 0.016249732058815296, 0.016249732058815292, 0.01500000000000001),
            (1, 0.03, 0.03, 0.6703200460356393, 10.0, 0.005, 0.004228265770786432, 0.004228265770786431, 0.005),
            (-1, 0.03, -0.0525, 1.0, 1.0, 0.015, 4.8825101943744394e-11, 4.8825102945754605e-11, 0.014999999990696102),
            (1, -0.0125, 0.09501744045, 0.6703200460356393, 10.0, 0.0085, 1.2874165085179648e-07, 1.2874165085357657e-07, 0.008499999999993743),
            (-1, 0.045, -0.01524948133, 0.5488116360940264, 30.0, 0.002, 1.9568874197671108e-11, 1.956887420443569e-11, 0.0019999999999791066),
            (1, -0.0125, -0.0176, 0.9900498337491681, 0.25, 0.0085, 0.005285317095643913, 0.005285317095643912, 0.008500000000000011),
            (-1, 0.045, 0.05, 0.9607894391523232, 1.0, 0.005, 0.005204190317054895, 0.0052041903170548945, 0.005000000000000002),
            (1, 0.045, 0.05843968006, 0.9048374180359595, 2.5, 0.0085, 0.0010131765588438188, 0.001013176558843818, 0.0085),
            (-1, -0.0125, -0.0129, 1.0, 0.25, 0.002, 0.00023043883694745326, 0.00023043883694745323, 0.002),
            (1, 0.0, -0.018, 0.9950124791926823, 0.25, 0.03, 0.018747564204121325, 0.018747564204121325, 0.03000000000000002),
            (-1, 0.045, 0.001518682173, 0.951229424500714, 2.5, 0.005, 2.4478070851656938e-11, 2.4478071176398525e-11, 0.0049999999979951845),
            (1, 0.0, -0.01275, 1.0012507815756226, 0.25, 0.0085, 0.01276757365240085, 0.012767573652400851, 0.00849999999999949),
            (-1, -0.005, 0.01160195772, 1.0125784515406344, 2.5, 0.03, 0.02872872195503797, 0.028728721955037968, 0.030000000000000002),
            (1, 0.045, 0.05843968006, 1.0, 2.5, 0.0085, 0.0011197332677101487, 0.0011197332677101478, 0.0085),
            (-1, 0.0125, 0.1200174404, 0.6703200460356393, 10.0, 0.0085, 0.07207122434021403, 0.07207122434021401, 0.00850000000002082),
            (1, 0.03, -0.230887907, 0.951229424500714, 2.5, 0.03, 0.24816425378167417, 0.24816425378167423, 0.02999999977904621),
            (-1, 0.045, 0.042, 1.0, 0.25, 0.015, 0.0017282912771058986, 0.0017282912771058986, 0.015),
            (1, 0.03, 0.03, 1.0, 10.0, 0.005, 0.0063078313050504015, 0.0063078313050504015, 0.005),
            (-1, 0.0125, 0.2022366596, 1.0, 10.0, 0.03, 0.19054215837635985, 0.19054215837635985, 0.030000000000000034),
            (1, 0.045, 0.045, 1.0, 10.0, 0.015, 0.018923493915151204, 0.0189234939151512, 0.015000000000000001),
            (-1, 0.0, -0.001264911064, 0.951229424500714, 2.5, 0.002, 0.0006931719027084076, 0.0006931719027084075, 0.0019999999999999996),
            (1, -0.005, -0.005, 1.161834242728283, 30.0, 0.015, 0.038080805355027676, 0.03808080535502767, 0.015000000000000001),
            (-1, 0.03, 0.032, 1.0012507815756226, 0.25, 0.002, 0.002011002885782474, 0.002011002885782474, 0.0020000000000000013),
        };

        // (x, phiTilde(x) = Phi(x) + phi(x) / x) from mpmath at 80 digits, rounded to the nearest double.
        static readonly (double X, double PhiTilde)[] PhiTildeReference =
        {
            (-1e-06, -398941.7804016322),
            (-0.001, -398.44247987255625),
            (-0.05, -7.488817087733652),
            (-0.3, -0.8892041403906996),
            (-1.0, -0.0833154705876863),
            (-2.0, -0.0042453513084148185),
            (-3.5, -1.6708833834692126e-05),
            (-4.0, -1.7863146081014167e-06),
            (-4.5, -1.5426934347115614e-07),
            (-6.0, -2.6059496599516108e-11),
            (-10.0, -7.474560254589328e-26),
            (-15.0, -1.6173500583526553e-53),
            (-20.0, -6.8500624736479e-92),
            (-30.0, -5.439855780304671e-201),
            (-37.0, -4.176214028411358e-303),
        };

        static void Close(double expected, double actual, double rel, double abs, string what)
        {
            Assert.True(Math.Abs(expected - actual) <= abs + rel * Math.Abs(expected),
                $"{what}: expected {expected:R}, got {actual:R}, relative {(actual - expected) / expected:E2}");
        }

        [Fact]
        public void PhiTilde_MatchesTheMpmathReferenceInTheDirectAndContinuedFractionRegions()
        {
            // Direct difference for x > -4 (cancellation costs at most x^2 = 16 ulps there), Mills-ratio continued fraction beyond.
            // The relative error is a few ulps; the far wing (x < -20) carries the rounding of exp(-x^2/2), x^2/2 * eps = 3e-14 at -30.
            foreach (var (x, expected) in PhiTildeReference)
            {
                double tolerance = Math.Max(8 * Eps, 0.5 * x * x * Eps * 4);
                Close(expected, BachelierKernels.PhiTilde(x), tolerance, 0.0, $"phiTilde({x})");
            }

            Assert.Equal(double.NegativeInfinity, BachelierKernels.PhiTilde(0.0));
            Assert.True(double.IsNaN(BachelierKernels.PhiTilde(0.5)));
            Assert.True(double.IsNaN(BachelierKernels.PhiTilde(double.NaN)));
            Assert.Equal(0.0, BachelierKernels.PhiTilde(-45.0));
        }

        [Fact]
        public void Price_MatchesMpmathAtMachinePrecisionEverywhere()
        {
            // The price is intrinsic + |F - K| (-phiTilde) with an accurate phiTilde: a few ulps even 5.5 standard deviations out
            // of the money, where the textbook formula has 1e-8 relative error (the QuantLib column).
            double worst = 0.0;
            foreach (var c in Table)
            {
                double price = BachelierKernels.Price(c.Sign, c.F, c.K, c.Df, c.T, c.Sigma);
                double error = Math.Abs(price / c.MpPrice - 1.0);
                worst = Math.Max(worst, error);
                Assert.True(error < 2e-14, $"F={c.F} K={c.K} T={c.T} sigma={c.Sigma}: {price:R} vs {c.MpPrice:R}");
            }

            _output.WriteLine($"max relative error to mpmath over {Table.Length} prices: {worst:E2}");
        }

        [Fact]
        public void Price_MatchesQuantLib()
        {
            // QuantLib evaluates s (F - K) Phi + v phi directly, so its relative error grows with the cancellation: below 1e-9
            // for moneyness above -4 (measured against mpmath: 1.4e-11 at worst on this table) and up to 2.1e-8 at x = -5.5.
            double worst = 0.0;
            foreach (var c in Table)
            {
                double price = BachelierKernels.Price(c.Sign, c.F, c.K, c.Df, c.T, c.Sigma);
                double error = Math.Abs(price / c.QlPrice - 1.0);
                worst = Math.Max(worst, error);
                Assert.True(error < 1e-7, $"F={c.F} K={c.K} T={c.T}: InFine {price:R}, QuantLib {c.QlPrice:R}");
                if (c.Sign * (c.F - c.K) / (c.Sigma * Math.Sqrt(c.T)) > -4.0)
                    Assert.True(error < 1e-9, $"F={c.F} K={c.K} T={c.T}: InFine {price:R}, QuantLib {c.QlPrice:R}");
            }

            _output.WriteLine($"max relative difference to QuantLib: {worst:E2}");
        }

        /// <summary>E[max(sign (X - K), 0)] for X ~ N(F, v^2) by composite Simpson over the exercise region only.</summary>
        static double Integrate(int sign, double forward, double strike, double v)
        {
            // Call: x in [K, hi]; put: x in [lo, K]. The integrand is smooth there; the density is negligible 14 sigma from F.
            double a, b;
            if (sign > 0) { a = strike; b = Math.Max(strike, forward) + 14 * v; }
            else { a = Math.Min(strike, forward) - 14 * v; b = strike; }
            const int n = 40000;
            double h = (b - a) / n, sum = 0.0;
            for (int i = 0; i <= n; i++)
            {
                double x = a + i * h;
                double z = (x - forward) / v;
                double w = i == 0 || i == n ? 1.0 : (i % 2 == 1 ? 4.0 : 2.0);
                sum += w * sign * (x - strike) * Math.Exp(-0.5 * z * z);
            }

            return sum * h / 3.0 / (v * Math.Sqrt(2.0 * Math.PI));
        }

        [Theory]
        [InlineData(0.03, 0.03, 0.01)]
        [InlineData(0.03, 0.025, 0.005)]
        [InlineData(0.03, 0.041, 0.0085)]
        [InlineData(-0.004, 0.0, 0.006)]
        [InlineData(-0.004, -0.02, 0.01)]
        [InlineData(0.0, 0.0, 0.02)]
        [InlineData(0.01, 0.06, 0.012)]
        [InlineData(0.01, -0.03, 0.012)]
        public void Price_MatchesNumericalIntegrationOfThePayoff(double forward, double strike, double v)
        {
            // Composite Simpson with 40000 intervals over the exercise region: the integrand is smooth (the kink at K is an end
            // point), the error is O(h^4) = far below 1e-12 and the summation error is of the order 1e-14 relative.
            foreach (int sign in new[] { 1, -1 })
            {
                double expected = Integrate(sign, forward, strike, v);
                double actual = BachelierKernels.NormalisedPrice(sign, forward, strike, v);
                Close(expected, actual, 1e-11, 0.0, $"sign {sign}");
            }
        }

        [Fact]
        public void PutCallParity_HoldsToRoundingForEveryCase()
        {
            // C - P = DF (F - K) exactly; both sides are accurate to a few ulps of the larger of the two prices.
            foreach (var c in Table)
            {
                double call = BachelierKernels.Price(1, c.F, c.K, c.Df, c.T, c.Sigma);
                double put = BachelierKernels.Price(-1, c.F, c.K, c.Df, c.T, c.Sigma);
                double scale = Math.Max(call, put);
                Assert.True(Math.Abs(call - put - c.Df * (c.F - c.K)) <= 8 * Eps * scale,
                    $"F={c.F} K={c.K}: C-P = {call - put:R}, DF(F-K) = {c.Df * (c.F - c.K):R}");
            }
        }

        [Fact]
        public void AtTheMoney_IsVOverSqrtTwoPi()
        {
            double v = 0.0123;
            Close(v / Math.Sqrt(2.0 * Math.PI), BachelierKernels.NormalisedPrice(1, 0.02, 0.02, v), 4 * Eps, 0.0, "ATM call");
            Close(v / Math.Sqrt(2.0 * Math.PI), BachelierKernels.NormalisedPrice(-1, -0.02, -0.02, v), 4 * Eps, 0.0, "ATM put");
        }

        [Fact]
        public void DegenerateInputs_GiveTheIntrinsicValueAndNeverNaN()
        {
            Assert.Equal(0.01, BachelierKernels.Price(1, 0.03, 0.02, 1.0, 1.0, 0.0), 15);
            Assert.Equal(0.0, BachelierKernels.Price(-1, 0.03, 0.02, 1.0, 1.0, 0.0));
            Assert.Equal(0.0095, BachelierKernels.Price(1, 0.03, 0.02, 0.95, 0.0, 0.01), 15); // T = 0
            Assert.Equal(0.0, BachelierKernels.Price(1, 0.02, 0.02, 1.0, 0.0, 0.01));
            Assert.True(double.IsNaN(BachelierKernels.Price(1, double.NaN, 0.02, 1.0, 1.0, 0.01)));
            Assert.True(double.IsNaN(BachelierKernels.Price(1, 0.02, 0.02, 1.0, double.NaN, 0.01)));

            BachelierKernels.Greeks(1, 0.03, 0.02, 0.0, 0.0, 0.01, out double price, out double delta, out double gamma, out double vega,
                out double theta, out double rho, out double vanna, out double volga, out double dual);
            Assert.Equal(0.01, price, 15);
            Assert.Equal(1.0, delta);
            Assert.Equal(0.0, gamma);
            Assert.Equal(0.0, vega);
            Assert.Equal(0.0, theta);
            Assert.Equal(0.0, rho);
            Assert.Equal(0.0, vanna);
            Assert.Equal(0.0, volga);
            Assert.Equal(-1.0, dual);

            // At the money with sigma = 0 and T > 0: the vega takes its limit phi(0) sqrt(T), gamma is infinite, delta 1/2.
            BachelierKernels.Greeks(1, 0.02, 0.02, 0.0, 4.0, 0.0, out price, out delta, out gamma, out vega,
                out theta, out rho, out vanna, out volga, out dual);
            Assert.Equal(0.0, price);
            Assert.Equal(0.5, delta);
            Assert.Equal(double.PositiveInfinity, gamma);
            Assert.Equal(2.0 / Math.Sqrt(2.0 * Math.PI), vega, 15);
        }

        static double Derivative(Func<double, double> f, double x, double h)
        {
            // five-point central stencil, error O(h^4)
            return (-f(x + 2 * h) + 8 * f(x + h) - 8 * f(x - h) + f(x - 2 * h)) / (12 * h);
        }

        static double SecondDerivative(Func<double, double> f, double x, double h)
        {
            return (-f(x + 2 * h) + 16 * f(x + h) - 30 * f(x) + 16 * f(x - h) - f(x - 2 * h)) / (12 * h * h);
        }

        [Theory]
        [InlineData(1, 0.03, 0.03, 1.0, 0.0085)]
        [InlineData(-1, 0.03, 0.025, 2.0, 0.0085)]
        [InlineData(1, 0.03, 0.045, 5.0, 0.006)]
        [InlineData(-1, -0.004, 0.003, 0.5, 0.01)]
        [InlineData(1, -0.004, -0.02, 10.0, 0.004)]
        [InlineData(-1, 0.0, -0.01, 0.25, 0.012)]
        public void Greeks_MatchFiniteDifferencesOfThePrice(int sign, double forward, double strike, double maturity, double sigma)
        {
            const double rate = 0.025;
            BachelierKernels.Greeks(sign, forward, strike, rate, maturity, sigma, out double price, out double delta, out double gamma,
                out double vega, out double theta, out double rho, out double vanna, out double volga, out double dual);

            double V(double f, double k, double t, double s, double r) => BachelierKernels.Price(sign, f, k, Math.Exp(-r * t), t, s);
            double v = sigma * Math.Sqrt(maturity);
            Close(V(forward, strike, maturity, sigma, rate), price, 4 * Eps, 0.0, "price");

            // Steps are fractions of the natural scale (v for the forward and strike, sigma and T for their own derivatives);
            // the stencil error is O(h^4 V'''''), the rounding error eps V / h^n, so each tolerance is the sum of the two.
            double scale = Math.Max(price, 1e-3 * v);
            Close(Derivative(f => V(f, strike, maturity, sigma, rate), forward, 1e-2 * v), delta, 1e-7, 1e-9, "delta");
            Close(Derivative(k => V(forward, k, maturity, sigma, rate), strike, 1e-2 * v), dual, 1e-7, 1e-9, "dual delta");
            Close(SecondDerivative(f => V(f, strike, maturity, sigma, rate), forward, 5e-2 * v), gamma, 1e-6, 1e-7 / v, "gamma");
            Close(Derivative(s => V(forward, strike, maturity, s, rate), sigma, 1e-2 * sigma), vega, 1e-7, 1e-9, "vega");
            Close(-Derivative(t => V(forward, strike, t, sigma, rate), maturity, 1e-2 * maturity), theta, 1e-7, 1e-9, "theta");
            Close(Derivative(r => V(forward, strike, maturity, sigma, r), rate, 1e-3), rho, 1e-7, 1e-9, "rho");
            Close(SecondDerivative(s => V(forward, strike, maturity, s, rate), sigma, 1e-2 * sigma), volga, 1e-6, 1e-7 * scale / (sigma * sigma), "volga");
            // vanna = d(delta)/d sigma, the delta being itself an exact derivative of the price.
            double DeltaAt(double s)
            {
                BachelierKernels.Greeks(sign, forward, strike, rate, maturity, s, out _, out double d, out _, out _, out _, out _, out _, out _, out _);
                return d;
            }

            Close(Derivative(DeltaAt, sigma, 1e-2 * sigma), vanna, 1e-7, 1e-9 / sigma, "vanna");
        }

        [Fact]
        public void Greeks_BatchKernelsMatchTheScalarOnes()
        {
            const int n = 7;
            var sign = new[] { 1, -1, 1, -1, 1, -1, 1 };
            var forward = new[] { 0.03, 0.03, -0.004, 0.0, 0.01, 0.045, 0.02 };
            var strike = new[] { 0.03, 0.025, 0.003, -0.01, 0.06, 0.04, 0.02 };
            var rate = new[] { 0.02, 0.0, 0.03, -0.005, 0.01, 0.04, 0.0 };
            var maturity = new[] { 1.0, 2.0, 0.5, 0.25, 10.0, 3.0, 0.0 };
            var sigma = new[] { 0.0085, 0.01, 0.006, 0.012, 0.004, 0.0, 0.01 };
            var discount = new double[n];
            for (int i = 0; i < n; i++) discount[i] = Math.Exp(-rate[i] * maturity[i]);

            // The [EntryPoint] loops read threadIdx and need the Hybridizer runtime (GPU test in ClosedFormCudaTests); the per-element
            // methods they call are plain code.
            var price = new double[n];
            var g = new double[9][];
            for (int k = 0; k < 9; k++) g[k] = new double[n];
            for (int i = 0; i < n; i++)
            {
                BachelierKernels.PriceAt(i, price, sign, forward, strike, discount, maturity, sigma);
                BachelierKernels.GreeksAt(i, g[0], g[1], g[2], g[3], g[4], g[5], g[6], g[7], g[8], sign, forward, strike, rate, maturity, sigma);
            }

            for (int i = 0; i < n; i++)
            {
                BachelierKernels.Greeks(sign[i], forward[i], strike[i], rate[i], maturity[i], sigma[i], out double p, out double de,
                    out double ga, out double ve, out double th, out double rh, out double va, out double vo, out double du);
                Assert.Equal(p, price[i], 14);
                Assert.Equal(p, g[0][i]);
                Assert.Equal(de, g[1][i]);
                Assert.Equal(ga, g[2][i]);
                Assert.Equal(ve, g[3][i]);
                Assert.Equal(th, g[4][i]);
                Assert.Equal(rh, g[5][i]);
                Assert.Equal(va, g[6][i]);
                Assert.Equal(vo, g[7][i]);
                Assert.Equal(du, g[8][i]);
            }
        }

        [Fact]
        public void HostApi_ValidatesAndAgreesWithTheKernels()
        {
            double p = Bachelier.Price(OptionType.Call, 0.03, 0.025, 0.97, 2.0, 0.0085);
            Assert.Equal(BachelierKernels.Price(1, 0.03, 0.025, 0.97, 2.0, 0.0085), p);
            Assert.Equal(BachelierKernels.NormalisedPrice(-1, 0.03, 0.025, 0.012), Bachelier.NormalisedPrice(OptionType.Put, 0.03, 0.025, 0.012));

            var greeks = Bachelier.Greeks(OptionType.Put, -0.004, 0.001, 0.02, 3.0, 0.009);
            BachelierKernels.Greeks(-1, -0.004, 0.001, 0.02, 3.0, 0.009, out double price, out double delta, out double gamma, out double vega,
                out double theta, out double rho, out double vanna, out double volga, out double dual);
            Assert.Equal(price, greeks.Price);
            Assert.Equal(delta, greeks.Delta);
            Assert.Equal(gamma, greeks.Gamma);
            Assert.Equal(vega, greeks.Vega);
            Assert.Equal(theta, greeks.Theta);
            Assert.Equal(rho, greeks.Rho);
            Assert.Equal(0.0, greeks.DividendRho);
            Assert.Equal(vanna, greeks.Vanna);
            Assert.Equal(volga, greeks.Volga);
            Assert.Equal(dual, greeks.DualDelta);

            Assert.Throws<ArgumentOutOfRangeException>(() => Bachelier.Price((OptionType)0, 0.03, 0.025, 1.0, 1.0, 0.01));
            Assert.Throws<ArgumentOutOfRangeException>(() => Bachelier.Price(OptionType.Call, double.NaN, 0.025, 1.0, 1.0, 0.01));
            Assert.Throws<ArgumentOutOfRangeException>(() => Bachelier.Price(OptionType.Call, 0.03, double.PositiveInfinity, 1.0, 1.0, 0.01));
            Assert.Throws<ArgumentOutOfRangeException>(() => Bachelier.Price(OptionType.Call, 0.03, 0.025, -1.0, 1.0, 0.01));
            Assert.Throws<ArgumentOutOfRangeException>(() => Bachelier.Price(OptionType.Call, 0.03, 0.025, 1.0, -1.0, 0.01));
            Assert.Throws<ArgumentOutOfRangeException>(() => Bachelier.Price(OptionType.Call, 0.03, 0.025, 1.0, 1.0, -0.01));
            Assert.Throws<ArgumentOutOfRangeException>(() => Bachelier.Greeks(OptionType.Call, 0.03, 0.025, double.NaN, 1.0, 0.01));
        }

        // ---------------------------------------------------------------------------------------------------------------
        // Normal implied volatility
        // ---------------------------------------------------------------------------------------------------------------

        [Fact]
        public void ImpliedVolatility_RecoversSigmaFromEveryQuantLibCase()
        {
            // Input: the QuantLib price. Output compared with the sigma that generated it. The price carries a relative
            // rounding error of a few eps, so the implied v is determined to (1 + price / timeValue) * few eps: that is the
            // tolerance. For the six cases whose QuantLib price is itself inexact (x = -5.5, deep in the money) the price error
            // dominates and is bounded by 2.1e-8 relative: they are checked on the mpmath price column instead.
            double worst = 0.0;
            foreach (var c in Table)
            {
                double v = c.Sigma * Math.Sqrt(c.T);
                double x = c.Sign * (c.F - c.K) / v;
                double iv = ImpliedVolatility.Bachelier(c.F, c.K, c.T, c.Df, c.MpPrice, c.Sign > 0 ? OptionType.Call : OptionType.Put);
                double intrinsic = c.Df * Math.Max(c.Sign * (c.F - c.K), 0.0);
                double timeValue = c.MpPrice - intrinsic;
                double conditioning = 1.0 + c.MpPrice / timeValue;
                double error = Math.Abs(iv / c.Sigma - 1.0);
                worst = Math.Max(worst, error / conditioning);
                Assert.True(error <= 16 * Eps * conditioning, $"x={x:F2} F={c.F} K={c.K}: {iv:R} vs {c.Sigma:R} (rel {error:E2}, conditioning {conditioning:E2})");
            }

            _output.WriteLine($"worst relative error / (1 + price/timeValue) over {Table.Length} cases: {worst / Eps:F2} eps");
        }

        [Fact]
        public void ImpliedVolatility_MatchesQuantLibToItsOwnAccuracy()
        {
            // QuantLib's value for the same QuantLib price. QuantLib is exact to 1e-12 for |x| <= 2 and degrades with its price
            // in the wings (6e-10 at x = -5.5, 7e-9 deep in the money): 1e-12 inside, 5e-8 anywhere.
            double worst = 0.0;
            foreach (var c in Table)
            {
                double v = c.Sigma * Math.Sqrt(c.T);
                double x = c.Sign * (c.F - c.K) / v;
                double iv = ImpliedVolatility.Bachelier(c.F, c.K, c.T, c.Df, c.QlPrice, c.Sign > 0 ? OptionType.Call : OptionType.Put);
                double error = Math.Abs(iv / c.QlIv - 1.0);
                if (Math.Abs(x) <= 2.0) Assert.True(error < 1e-12, $"x={x:F2}: InFine {iv:R}, QuantLib {c.QlIv:R}");
                Assert.True(error < 5e-8, $"x={x:F2}: InFine {iv:R}, QuantLib {c.QlIv:R}");
                worst = Math.Max(worst, error);
            }

            _output.WriteLine($"max relative difference to QuantLib implied vol: {worst:E2}");
        }

        [Fact]
        public void StandardDeviation_InvertsPhiTildeToFullPrecisionFromTheFarWingToTheMoney()
        {
            // The time value |F - K| (-phiTilde(x)) is rebuilt from the mpmath phiTilde, so this is independent of the library's
            // own phiTilde; the answer is v = |F - K| / |x|. Jäckel's guess plus one Householder step: a few ulps up to x = -37
            // (|phiTilde| = 4e-303); the far wing carries the rounding of the price's exp(-x^2/2) factor, x^2/2 eps.
            const double distance = 0.01;
            foreach (var (x, phiTilde) in PhiTildeReference)
            {
                double timeValue = distance * -phiTilde;
                double expected = distance / -x;
                double tolerance = Math.Max(16 * Eps, 0.5 * x * x * Eps * 4);
                // out-of-the-money call and put (forward 0.03)
                Close(expected, BachelierKernels.StandardDeviation(1, timeValue, 0.03, 0.03 + distance, 1.0), tolerance, 0.0, $"call, x = {x}");
                Close(expected, BachelierKernels.StandardDeviation(-1, timeValue, 0.03, 0.03 - distance, 1.0), tolerance, 0.0, $"put, x = {x}");
                // in-the-money call: intrinsic value plus the same time value; the time value is a difference of two numbers of the
                // price's size, so the answer is only as precise as (1 + price / timeValue) eps
                double itm = distance + timeValue;
                double conditioned = tolerance + 8 * Eps * (1.0 + itm / timeValue);
                if (timeValue > 1e-12 * distance)
                    Close(expected, BachelierKernels.StandardDeviation(1, itm, 0.03, 0.03 - distance, 1.0), conditioned, 0.0, $"ITM call, x = {x}");
            }
        }

        [Fact]
        public void ImpliedVolatility_RoundTripsOnAWideGrid()
        {
            // Forwards and strikes of both signs, expiries from one day to 50 years, normal vols from 1 bp to 500 bp, moneyness
            // from -8 to +8 standard deviations, calls and puts. The price is the library's own (accurate in the wings), and the
            // implied v must come back to (1 + price / timeValue) * few eps: the information the price holds on the volatility.
            double worst = 0.0;
            int count = 0;
            foreach (double forward in new[] { -0.01, 0.0, 0.03 })
                foreach (double maturity in new[] { 1.0 / 365.0, 0.25, 1.0, 10.0, 50.0 })
                    foreach (double sigma in new[] { 1e-4, 0.003, 0.01, 0.05 })
                        foreach (double x in new[] { -8.0, -4.0, -2.0, -1.0, -0.1, 0.0, 0.1, 1.0, 2.0, 4.0, 8.0 })
                            foreach (int sign in new[] { 1, -1 })
                            {
                                double v = sigma * Math.Sqrt(maturity);
                                double strike = forward - sign * x * v;
                                double discount = Math.Exp(-0.02 * maturity);
                                double price = BachelierKernels.Price(sign, forward, strike, discount, maturity, sigma);
                                double intrinsic = discount * Math.Max(sign * (forward - strike), 0.0);
                                double timeValue = price - intrinsic;
                                if (timeValue <= 0.0 || price / timeValue > 1e6) continue; // the time value is below the rounding of the price
                                double conditioning = 1.0 + price / timeValue;
                                double iv = BachelierKernels.ImpliedVolatility(sign, price, forward, strike, discount, maturity);
                                double error = Math.Abs(iv / sigma - 1.0);
                                worst = Math.Max(worst, error / conditioning);
                                count++;
                                Assert.True(error <= 16 * Eps * conditioning,
                                    $"F={forward} T={maturity} sigma={sigma} x={x} sign={sign}: {iv:R} (rel {error:E2}, conditioning {conditioning:E2})");
                            }

            _output.WriteLine($"{count} round trips, worst relative error / conditioning: {worst / Eps:F2} eps");
            Assert.True(count > 1000);
        }

        [Fact]
        public void ImpliedVolatility_HandlesTheIntrinsicAndZeroTimeValueCasesExplicitly()
        {
            // price == discounted intrinsic: volatility 0 (call and put, either side of the money)
            // (discount factor 0.5 so that price / DF is exactly the intrinsic value in floating point)
            Assert.Equal(0.0, ImpliedVolatility.Bachelier(0.03, 0.02, 1.0, 0.5, 0.5 * (0.03 - 0.02), OptionType.Call));
            Assert.Equal(0.0, ImpliedVolatility.Bachelier(0.03, 0.04, 2.0, 0.5, 0.5 * (0.04 - 0.03), OptionType.Put));
            Assert.Equal(0.0, ImpliedVolatility.Bachelier(0.03, 0.04, 2.0, 0.9, 0.0, OptionType.Call));
            Assert.Equal(0.0, ImpliedVolatility.Bachelier(0.03, 0.03, 2.0, 0.9, 0.0, OptionType.Call));
            // price below the intrinsic value: no volatility explains it
            Assert.True(double.IsNaN(ImpliedVolatility.Bachelier(0.03, 0.02, 1.0, 0.95, 0.95 * 0.01 * (1 - 1e-9), OptionType.Call)));
            // at the money: v = price sqrt(2 pi) / DF, no root finding
            double atm = ImpliedVolatility.Bachelier(0.03, 0.03, 4.0, 0.9, 0.9 * 0.01 / Math.Sqrt(2 * Math.PI) * 2.0, OptionType.Put);
            Close(0.01, atm, 2 * Eps, 0.0, "ATM implied vol");
            // there is no upper bound on a Bachelier price: a huge price gives a huge but finite volatility
            double big = ImpliedVolatility.Bachelier(0.03, 0.03, 1.0, 1.0, 1.0e6, OptionType.Call);
            Close(1.0e6 * Math.Sqrt(2 * Math.PI), big, 2 * Eps, 0.0, "huge price");
            // negative forwards and strikes, and a strike on the other side of zero
            double neg = ImpliedVolatility.Bachelier(-0.012, -0.004, 3.0, 0.97, BachelierKernels.Price(1, -0.012, -0.004, 0.97, 3.0, 0.007), OptionType.Call);
            Close(0.007, neg, 1e-13, 0.0, "negative forward and strike");
            // a time value that underflows relative to |F - K|: 0 rather than NaN or garbage
            Assert.Equal(0.0, BachelierKernels.StandardDeviation(1, 5e-324, 0.0, 1000.0, 1.0));
            // the smallest time value that still registers: phiTilde = -5e-324 at x = -38.3 (a single bit of information), only the initial guess is available there
            Close(1.0 / 38.3, BachelierKernels.StandardDeviation(1, 5e-324, 0.0, 1.0, 1.0), 1e-2, 0.0, "denormal time value");
            // kernel conventions
            Assert.True(double.IsNaN(BachelierKernels.ImpliedVolatility(1, 0.01, 0.03, 0.02, 1.0, 0.0)));
            Assert.True(double.IsNaN(BachelierKernels.ImpliedVolatility(1, 0.01, 0.03, 0.02, 1.0, double.NaN)));
            Assert.True(double.IsNaN(BachelierKernels.StandardDeviation(1, -0.01, 0.03, 0.02, 1.0)));
            Assert.True(double.IsNaN(BachelierKernels.StandardDeviation(0, 0.01, 0.03, 0.02, 1.0)));
            Assert.True(double.IsNaN(BachelierKernels.StandardDeviation(1, 0.01, double.NaN, 0.02, 1.0)));
            Assert.True(double.IsNaN(BachelierKernels.StandardDeviation(1, 0.01, 0.03, 0.02, 0.0)));
        }

        [Fact]
        public void ImpliedVolatility_HostApiValidatesAndBatchKernelMatches()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => ImpliedVolatility.Bachelier(0.03, 0.02, 0.0, 1.0, 0.01, OptionType.Call));
            Assert.Throws<ArgumentOutOfRangeException>(() => ImpliedVolatility.Bachelier(0.03, 0.02, 1.0, 0.0, 0.01, OptionType.Call));
            Assert.Throws<ArgumentOutOfRangeException>(() => ImpliedVolatility.Bachelier(0.03, 0.02, 1.0, 1.0, -0.01, OptionType.Call));
            Assert.Throws<ArgumentOutOfRangeException>(() => ImpliedVolatility.Bachelier(double.NaN, 0.02, 1.0, 1.0, 0.01, OptionType.Call));
            Assert.Throws<ArgumentOutOfRangeException>(() => ImpliedVolatility.Bachelier(0.03, 0.02, 1.0, 1.0, 0.01, (OptionType)7));
            Assert.Throws<ArgumentOutOfRangeException>(() => ImpliedVolatility.BachelierStandardDeviation(0.03, 0.02, 1.0, double.PositiveInfinity, OptionType.Call));

            double price = Bachelier.Price(OptionType.Put, 0.01, 0.015, 0.98, 2.0, 0.0075);
            double sd = ImpliedVolatility.BachelierStandardDeviation(0.01, 0.015, 0.98, price, OptionType.Put);
            Close(0.0075 * Math.Sqrt(2.0), sd, 1e-13, 0.0, "standard deviation");

            const int n = 5;
            var sign = new[] { 1, -1, 1, -1, 1 };
            var forward = new[] { 0.03, 0.01, -0.005, 0.02, 0.0 };
            var strike = new[] { 0.035, 0.015, -0.01, 0.02, 0.0 };
            var maturity = new[] { 1.0, 2.0, 5.0, 10.0, 0.5 };
            var sigma = new[] { 0.008, 0.0075, 0.01, 0.005, 0.012 };
            var discount = new[] { 0.97, 0.98, 0.9, 0.85, 0.99 };
            var prices = new double[n];
            var iv = new double[n];
            for (int i = 0; i < n; i++) BachelierKernels.PriceAt(i, prices, sign, forward, strike, discount, maturity, sigma);
            for (int i = 0; i < n; i++) BachelierKernels.ImpliedVolatilityAt(i, iv, sign, prices, forward, strike, discount, maturity);
            for (int i = 0; i < n; i++) Close(sigma[i], iv[i], 1e-13, 0.0, $"batch {i}");
        }
    }
}
