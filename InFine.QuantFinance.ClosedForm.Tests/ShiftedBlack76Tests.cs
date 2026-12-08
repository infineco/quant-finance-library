using System;
using InFine.QuantFinance.ClosedForm;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    /// <summary>
    /// Shifted (displaced) Black-76: prices and implied volatilities against QuantLib 1.44's <c>blackFormula</c> with a
    /// displacement, Greeks against finite differences of the shifted price, the identity with Black-76 on the displaced forward
    /// and strike, validation. Plain doubles only.
    /// </summary>
    public class ShiftedBlack76Tests
    {
        const double Eps = 2.220446049250313e-16;
        readonly ITestOutputHelper _output;

        public ShiftedBlack76Tests(ITestOutputHelper output) { _output = output; }

        // (sign, forward, strike, discount factor, maturity, shifted lognormal sigma, shift, QuantLib price, QuantLib implied vol).
        // QuantLib 1.44 (Python wheel): ql.blackFormula(optionType, strike, forward, sigma sqrt(T), discount, displacement) and
        // ql.blackFormulaImpliedStdDev(optionType, strike, forward, price, discount, displacement, guess = null, accuracy = 1e-15,
        // maxIterations = 200) / sqrt(T), on 40 seeded cases: shifts of 0 to 5%, forwards from -0.8% to 4.25%, strikes from 3 standard
        // deviations out of the money to 2.5 in the money (on the shifted lognormal scale), expiries 0.25 to 30 years, vols 10% to 120%.
        // QuantLib's solver returns the generating sigma to 3.3e-13 relative.
        static readonly (int Sign, double F, double K, double Df, double T, double Sigma, double Shift, double QlPrice, double QlIv)[] Table =
        {
            (1, -0.008, -0.0199005067751, 1.0, 30.0, 0.35, 0.02, 0.011903376512757202, 0.3500000000000095),
            (-1, 0.03, 1.80991172218, 1.0, 1.0, 1.2, 0.02, 1.7800304443020012, 1.2000000000001267),
            (1, -0.008, -0.008, 1.0, 0.25, 0.2, 0.02, 0.0004785313401209394, 0.20000000000000043),
            (-1, -0.003, -0.003, 0.30119421191220214, 30.0, 0.1, 0.02, 0.0011050059939300499, 0.09999999999999999),
            (1, 0.03, 0.0119524654438, 1.0, 1.0, 0.6, 0.01, 0.019487213886858236, 0.599999999999999),
            (-1, 0.0, 0.0, 1.0, 10.0, 0.2, 0.01, 0.002481703659541508, 0.19999999999999996),
            (1, 0.0425, 813.019286616, 0.5488116360940264, 30.0, 1.2, 0.0, 0.022082023777674806, 1.2),
            (-1, 0.0425, 0.0856612370205, 1.005012520859401, 1.0, 0.2, 0.01, 0.0433830037322472, 0.19999999999996443),
            (1, 0.0425, -0.00630167887285, 0.6703200460356393, 10.0, 1.2, 0.02, 0.04082600251056575, 1.1999999999999995),
            (-1, 0.0, -0.0299580582408, 0.5488116360940264, 30.0, 1.2, 0.03, 2.2612692426634584e-05, 1.1999999999999995),
            (1, 0.0425, 0.0270305199273, 1.005012520859401, 1.0, 0.6, 0.03, 0.024292130488956096, 0.6000000000000001),
            (-1, -0.003, -0.0304074850751, 0.9801986733067553, 1.0, 0.35, 0.05, 2.0600200311568838e-05, 0.3500000000000001),
            (1, -0.003, -0.003, 1.0, 1.0, 0.1, 0.02, 0.0006779193985046652, 0.10000000000000024),
            (-1, 0.03, 0.0437039662586, 1.0125784515406344, 2.5, 0.2, 0.05, 0.019325196123657525, 0.19999999999999993),
            (1, 0.0, 0.157482697884, 0.951229424500714, 2.5, 0.6, 0.05, 0.0024838101452354672, 0.6),
            (-1, 0.0, 0.125145758766, 0.5488116360940264, 30.0, 0.6, 0.03, 0.08169673828863373, 0.5999999999999996),
            (1, 0.005, 0.005, 1.0, 30.0, 0.1, 0.0, 0.001079043852991905, 0.1),
            (-1, 0.0425, 19.6382703273, 0.5488116360940264, 30.0, 0.35, 0.02, 10.754686586047166, 0.3500000000000828),
            (1, 0.03, 0.00903582635737, 0.9607894391523232, 1.0, 1.2, 0.0, 0.0215541045089437, 1.199999999999999),
            (-1, -0.003, -0.00461776389339, 1.0012507815756226, 0.25, 0.2, 0.02, 0.00013479014639098847, 0.20000000000000062),
            (1, 0.005, 0.00762927295189, 1.005012520859401, 1.0, 0.2, 0.02, 0.0010422404072356, 0.19999999999999982),
            (-1, 0.0, -0.0170007397424, 0.8187307530779818, 10.0, 0.6, 0.02, 0.0007572624375074433, 0.6000000000000003),
            (1, -0.003, -0.003, 1.0, 10.0, 0.1, 0.01, 0.0008794305718597578, 0.09999999999999999),
            (-1, 0.03, 0.017197671664, 1.0012507815756226, 0.25, 1.2, 0.03, 0.007210242684426972, 1.1999999999999993),
            (1, -0.008, -0.00949859909874, 0.951229424500714, 2.5, 0.35, 0.01, 0.0014265349245632805, 0.3500000000000015),
            (-1, 0.03, 1.09684731602, 0.6703200460356393, 10.0, 0.35, 0.01, 0.7151814002636965, 0.3500000000000386),
            (1, 0.0425, 0.049377955316, 1.0012507815756226, 0.25, 0.2, 0.0, 0.00013430112285265603, 0.2000000000000009),
            (-1, 0.0, 191.288655674, 1.0, 30.0, 1.2, 0.01, 191.2981229847473, 1.1999999999996036),
            (1, 0.0, 2.95515587375, 1.0125784515406344, 2.5, 1.2, 0.01, 8.574138668188159e-05, 1.1999999999999995),
            (-1, 0.0425, 0.0462171544873, 1.005012520859401, 1.0, 0.1, 0.03, 0.005212542795404025, 0.09999999999999962),
            (1, 0.0425, 0.176360293202, 0.951229424500714, 2.5, 0.6, 0.0, 0.0021112386234363543, 0.5999999999999999),
            (-1, -0.003, 0.272733675465, 0.951229424500714, 2.5, 1.2, 0.02, 0.2649907504319368, 1.1999999999999997),
            (1, 0.0, -0.00850015355094, 1.0, 2.5, 0.35, 0.02, 0.009182630371227534, 0.34999999999999976),
            (-1, -0.003, -0.00999021358952, 0.5488116360940264, 30.0, 1.2, 0.01, 5.276294899548386e-06, 1.2000000000000013),
            (1, 0.03, 0.37009865665, 0.6703200460356393, 10.0, 1.2, 0.03, 0.03474094922693091, 1.2000000000000002),
            (-1, 0.0, 0.0, 0.9900498337491681, 0.25, 0.2, 0.03, 0.0011844246843262574, 0.20000000000000062),
            (1, 0.0425, 0.0723363897382, 0.9950124791926823, 0.25, 0.6, 0.01, 0.0005705077952998676, 0.6000000000000016),
            (-1, 0.0425, 0.0425, 0.6703200460356393, 10.0, 0.2, 0.03, 0.012060633907002415, 0.2000000000000001),
            (1, 0.0425, 0.00925995677453, 0.6703200460356393, 10.0, 0.6, 0.02, 0.03245857452722055, 0.6000000000000002),
            (-1, 0.005, -0.0197927224481, 1.0, 30.0, 0.35, 0.02, 5.978620120708816e-06, 0.35000000000000003),
        };

        static void Close(double expected, double actual, double rel, double abs, string what)
        {
            Assert.True(Math.Abs(expected - actual) <= abs + rel * Math.Abs(expected),
                $"{what}: expected {expected:R}, got {actual:R}, relative {(actual - expected) / expected:E2}");
        }

        static OptionType TypeOf(int sign) => sign > 0 ? OptionType.Call : OptionType.Put;

        [Fact]
        public void Price_MatchesQuantLibBlackFormulaWithDisplacement()
        {
            // Both sides evaluate a Black formula on the displaced inputs with a double-precision normal CDF: a few ulps of the price,
            // except where the price is a small difference (deep out of the money): 2e-12 relative is asserted (4.9e-13 measured).
            double worst = 0.0;
            foreach (var c in Table)
            {
                double price = ShiftedBlack76.Price(TypeOf(c.Sign), c.F, c.K, c.Df, c.T, c.Sigma, c.Shift);
                double error = Math.Abs(price / c.QlPrice - 1.0);
                worst = Math.Max(worst, error);
                Assert.True(error < 2e-12, $"F={c.F} K={c.K} shift={c.Shift}: {price:R} vs {c.QlPrice:R}");
            }

            _output.WriteLine($"max relative difference to QuantLib over {Table.Length} prices: {worst:E2}");
        }

        [Fact]
        public void ImpliedVolatility_MatchesQuantLibAndRecoversTheGeneratingVolatility()
        {
            // Against QuantLib's own value for QuantLib's price: its Newton solver is good to 3.3e-13, so 2e-12. Against the
            // generating sigma the bound is the conditioning of the price, (1 + price / timeValue) * few eps, as for Black-76.
            double worstQl = 0.0, worstTrue = 0.0;
            foreach (var c in Table)
            {
                var type = TypeOf(c.Sign);
                double iv = ImpliedVolatility.ShiftedBlack76(c.F, c.K, c.T, c.Df, c.QlPrice, type, c.Shift);
                double errorQl = Math.Abs(iv / c.QlIv - 1.0);
                worstQl = Math.Max(worstQl, errorQl);
                Assert.True(errorQl < 2e-12, $"F={c.F} K={c.K} shift={c.Shift}: {iv:R} vs QuantLib {c.QlIv:R}");

                double price = ShiftedBlack76.Price(type, c.F, c.K, c.Df, c.T, c.Sigma, c.Shift);
                double intrinsic = c.Df * Math.Max(c.Sign * (c.F - c.K), 0.0);
                double conditioning = 1.0 + price / (price - intrinsic);
                double ivTrue = ImpliedVolatility.ShiftedBlack76(c.F, c.K, c.T, c.Df, price, type, c.Shift);
                double errorTrue = Math.Abs(ivTrue / c.Sigma - 1.0);
                worstTrue = Math.Max(worstTrue, errorTrue / conditioning);
                Assert.True(errorTrue <= 64 * Eps * conditioning, $"F={c.F} K={c.K} shift={c.Shift}: {ivTrue:R} vs {c.Sigma:R} (conditioning {conditioning:E2})");
            }

            _output.WriteLine($"max relative difference of the implied vol to QuantLib {worstQl:E2}; round trip error / conditioning {worstTrue / Eps:F1} eps");
        }

        [Fact]
        public void ShiftedBlack_IsBlack76OnTheDisplacedForwardAndStrike()
        {
            // The definition of the model: shift = 0 is exactly Black-76, and a shift moves F and K only.
            foreach (var c in Table)
            {
                var type = TypeOf(c.Sign);
                Assert.Equal(Black76.Price(type, c.F + c.Shift, c.K + c.Shift, c.Df, c.T, c.Sigma),
                    ShiftedBlack76.Price(type, c.F, c.K, c.Df, c.T, c.Sigma, c.Shift));
            }

            Assert.Equal(Black76.Price(OptionType.Call, 0.03, 0.025, 0.97, 2.0, 0.3),
                ShiftedBlack76.Price(OptionType.Call, 0.03, 0.025, 0.97, 2.0, 0.3, 0.0));
            // a normal-like limit: shift -> large and sigma ~ s / shift gives the Bachelier price (second-order in x/shift)
            const double shift = 1000.0;
            double bachelier = Bachelier.Price(OptionType.Call, 0.03, 0.025, 1.0, 2.0, 0.008);
            double shifted = ShiftedBlack76.Price(OptionType.Call, 0.03, 0.025, 1.0, 2.0, 0.008 / (0.03 + shift), shift);
            Close(bachelier, shifted, 1e-4, 0.0, "large shift limit");
        }

        [Theory]
        [InlineData(1, 0.03, 0.03, 1.0, 0.35, 0.02)]
        [InlineData(-1, 0.03, 0.02, 2.0, 0.45, 0.02)]
        [InlineData(1, -0.003, 0.004, 5.0, 0.6, 0.01)]
        [InlineData(-1, -0.003, -0.006, 0.5, 0.9, 0.01)]
        [InlineData(1, 0.0, -0.01, 10.0, 0.3, 0.03)]
        public void Greeks_MatchFiniteDifferencesOfTheShiftedPrice(int sign, double forward, double strike, double maturity, double sigma, double shift)
        {
            const double rate = 0.025;
            var type = TypeOf(sign);
            var g = ShiftedBlack76.Greeks(type, forward, strike, rate, maturity, sigma, shift);

            double V(double f, double k, double t, double s, double r) => ShiftedBlack76.Price(type, f, k, Math.Exp(-r * t), t, s, shift);
            double D1(Func<double, double> f, double x, double h) => (-f(x + 2 * h) + 8 * f(x + h) - 8 * f(x - h) + f(x - 2 * h)) / (12 * h);
            double D2(Func<double, double> f, double x, double h) => (-f(x + 2 * h) + 16 * f(x + h) - 30 * f(x) + 16 * f(x - h) - f(x - 2 * h)) / (12 * h * h);

            // five-point stencils (error O(h^4)); steps are small fractions of the shifted forward, sigma and the maturity
            double s0 = forward + shift;
            Close(V(forward, strike, maturity, sigma, rate), g.Price, 4 * Eps, 0.0, "price");
            Close(D1(f => V(f, strike, maturity, sigma, rate), forward, 1e-3 * s0), g.Delta, 1e-8, 1e-10, "delta");
            Close(D2(f => V(f, strike, maturity, sigma, rate), forward, 5e-3 * s0), g.Gamma, 1e-6, 1e-8, "gamma");
            Close(D1(k => V(forward, k, maturity, sigma, rate), strike, 1e-3 * (strike + shift)), g.DualDelta, 1e-8, 1e-10, "dual delta");
            Close(D1(s => V(forward, strike, maturity, s, rate), sigma, 1e-3 * sigma), g.Vega, 1e-8, 1e-10, "vega");
            Close(D2(s => V(forward, strike, maturity, s, rate), sigma, 5e-3 * sigma), g.Volga, 1e-6, 1e-8, "volga");
            Close(-D1(t => V(forward, strike, t, sigma, rate), maturity, 1e-3 * maturity), g.Theta, 1e-8, 1e-10, "theta");
            Close(D1(r => V(forward, strike, maturity, sigma, r), rate, 1e-3), g.Rho, 1e-8, 1e-10, "rho");
            Assert.Equal(0.0, g.DividendRho);
        }

        [Fact]
        public void KernelsAndHostApi_AgreeAndValidate()
        {
            foreach (var c in Table)
            {
                var price = new double[1];
                ShiftedBlack76Kernels.PriceAt(0, price, new[] { c.Sign }, new[] { c.F }, new[] { c.K }, new[] { c.Df }, new[] { c.T },
                    new[] { c.Sigma }, new[] { c.Shift });
                Assert.Equal(ShiftedBlack76.Price(TypeOf(c.Sign), c.F, c.K, c.Df, c.T, c.Sigma, c.Shift), price[0]);
                var iv = new double[1];
                ShiftedBlack76Kernels.ImpliedVolatilityAt(0, iv, new[] { c.Sign }, price, new[] { c.F }, new[] { c.K }, new[] { c.Df },
                    new[] { c.T }, new[] { c.Shift });
                Assert.Equal(ImpliedVolatility.ShiftedBlack76(c.F, c.K, c.T, c.Df, price[0], TypeOf(c.Sign), c.Shift), iv[0]);
            }

            // F + shift or K + shift not positive: the host API refuses, the kernel gives its degenerate limits (intrinsic / NaN)
            Assert.Throws<ArgumentOutOfRangeException>(() => ShiftedBlack76.Price(OptionType.Call, -0.03, 0.01, 1.0, 1.0, 0.3, 0.02));
            Assert.Throws<ArgumentOutOfRangeException>(() => ShiftedBlack76.Price(OptionType.Call, 0.03, -0.02, 1.0, 1.0, 0.3, 0.02));
            Assert.Throws<ArgumentOutOfRangeException>(() => ShiftedBlack76.Greeks(OptionType.Put, 0.03, 0.03, 0.01, 1.0, 0.3, -0.03));
            Assert.Throws<ArgumentOutOfRangeException>(() => ShiftedBlack76.Price(OptionType.Call, 0.03, 0.03, 1.0, 1.0, 0.3, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => ShiftedBlack76.Price(OptionType.Call, 0.03, 0.03, 1.0, 1.0, -0.3, 0.02));
            Assert.Throws<ArgumentOutOfRangeException>(() => ShiftedBlack76.Price((OptionType)3, 0.03, 0.03, 1.0, 1.0, 0.3, 0.02));
            Assert.Throws<ArgumentOutOfRangeException>(() => ImpliedVolatility.ShiftedBlack76(0.03, -0.03, 1.0, 1.0, 0.01, OptionType.Call, 0.02));
            Assert.Throws<ArgumentOutOfRangeException>(() => ImpliedVolatility.ShiftedBlack76(0.03, 0.03, 0.0, 1.0, 0.01, OptionType.Call, 0.02));
            Assert.Equal(0.01, ShiftedBlack76Kernels.Price(1, 0.03, 0.02, 1.0, 1.0, 0.0, 0.02), 15);
            Assert.True(double.IsNaN(ShiftedBlack76Kernels.ImpliedVolatility(1, 0.01, -0.03, 0.01, 1.0, 1.0, 0.02)));
        }
    }
}
