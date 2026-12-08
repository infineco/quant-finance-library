using System;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Volatility;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// The finite-difference engines under the Dupire local volatility of an SSVI surface
    /// (<see cref="LocalVolatilities.FromSurface"/>). The reference is the implied volatility surface itself: with its own local
    /// volatility the PDE must reproduce the European prices of the SSVI smile, which is the noise-free version of the Monte
    /// Carlo check of the coherence tests.
    /// </summary>
    public class LocalVolatilitySurfaceTests
    {
        private const double Spot = 100.0, Rate = 0.03, Dividend = 0.015;

        // Arbitrage-free SSVI: eta (1 + |rho|) = 1.26 <= 2, gamma in (0, 1/2], increasing thetas; monotone cubic theta so the local
        // volatility is continuous at the pillars. The surface of the local volatility tests of Volatility and Coherence.
        private static readonly SsviParameters Parameters = new SsviParameters(-0.4, 0.9, 0.4);
        private static readonly double[] Pillars = { 182.0 / 365, 1.0, 2.0, 3.0 };
        private static readonly double[] Thetas = { 0.02, 0.045, 0.10, 0.17 };

        private readonly ITestOutputHelper _output;

        public LocalVolatilitySurfaceTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private sealed class CarryForward : IForwardCurve
        {
            public double Forward(double t) => Spot * Math.Exp((Rate - Dividend) * t);
        }

        /// <summary>w(t, k) = sigma^2 t: the Black-Scholes smile, whose local volatility is sigma everywhere.</summary>
        private sealed class FlatSurface : VolatilitySurface
        {
            private readonly double _sigma;

            public FlatSurface(double sigma) : base(new CarryForward())
            {
                _sigma = sigma;
            }

            public override ITotalVarianceSlice Slice(double t) => new FlatSlice(_sigma * _sigma * t);

            private readonly struct FlatSlice : ITotalVarianceSlice
            {
                private readonly double _w;

                public FlatSlice(double w)
                {
                    _w = w;
                }

                public double TotalVariance(double k) => _w;

                public double TotalVarianceDerivative(double k) => 0.0;

                public double TotalVarianceSecondDerivative(double k) => 0.0;
            }
        }

        private static SsviVolatilitySurface Ssvi() =>
            new SsviVolatilitySurface(new CarryForward(), Parameters, Pillars, Thetas, SsviThetaInterpolation.MonotoneCubic);

        private static PdeMarket MarketOf(LocalVolatilitySurface local, double minimumTime = LocalVolatilities.DefaultMinimumTime) =>
            new PdeMarket(Spot, LocalVolatilities.FromSurface(local, minimumTime), new FlatRate(Rate), new FlatRate(Dividend));

        [Fact]
        public void FromSurface_IsTheSurfaceAfterTheMinimumTime_AndConstantBeforeIt()
        {
            var local = new LocalVolatilitySurface(Ssvi());
            var sigma = LocalVolatilities.FromSurface(local, 0.01);
            foreach (var s in new[] { 60.0, 100.0, 170.0 })
            {
                Assert.Equal(local.LocalVolatility(0.5, s), sigma(0.5, s));
                Assert.Equal(local.LocalVolatility(0.01, s), sigma(0.01, s));
                var floor = local.LocalVolatility(0.01, s);
                Assert.Equal(floor, sigma(0.0, s));
                Assert.Equal(floor, sigma(0.004, s));
            }
            // The default is documented and positive.
            Assert.Equal(local.LocalVolatility(LocalVolatilities.DefaultMinimumTime, 100.0), LocalVolatilities.FromSurface(local)(0.0, 100.0));
            Assert.Throws<ArgumentNullException>(() => LocalVolatilities.FromSurface(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalVolatilities.FromSurface(local, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalVolatilities.FromSurface(local, -1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalVolatilities.FromSurface(local, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalVolatilities.FromSurface(local, double.PositiveInfinity));
        }

        [Fact]
        public void FlatSurface_GivesTheBlackScholesPrice()
        {
            // A flat implied surface has the constant local volatility sigma, so the engine is the plain Black-Scholes one and the
            // closed form is the reference. 400 x 400 nodes: the tolerance is that of EuropeanEngineTests (1e-4 + 5e-5 of the price;
            // measured here 2.5e-4 on a price of 11.5).
            const double sigma = 0.22;
            var local = new LocalVolatilitySurface(new FlatSurface(sigma));
            var engine = new FdBlackScholesVanillaEngine(MarketOf(local), new PdeOptions { TimeSteps = 400, SpaceNodes = 400 });
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
                foreach (var strike in new[] { 80.0, 100.0, 125.0 })
                {
                    var expected = BlackScholes.Price(type, Spot, strike, 1.5, Rate, Dividend, sigma);
                    Approx.Close(expected, engine.European(type, strike, 1.5).Price, 1e-4 + 5e-5 * expected, $"{type} K={strike}");
                }
        }

        [Fact]
        public void SsviSurface_IsRepricedByThePdeUnderItsLocalVolatility()
        {
            // Dupire: the model with the local volatility of an arbitrage-free surface has that surface's European prices. Price
            // out-of-the-money options (puts for k < 0, calls for k >= 0; K = F exp(k), k in {-0.3, -0.15, 0, 0.15, 0.3}) at five
            // maturities from 0.25 to 3 years and compare the Black implied volatility of the PDE price with the SSVI one. The
            // reference is the closed SSVI formula, not another pricer.
            //
            // Error sources, all measured (see the table written to the test output): (1) the grid: the engine is second order, the
            // error of the 400 x 800 grid (time steps x space nodes) is below 0.2 bp of volatility and that of 800 x 1600 is below
            // 0.25 bp with no pattern (the residual is then the bias below); (2) the floor on the time: the surface is extended
            // constantly below 1e-3 year, which changes the total variance of the option by the difference between the local
            // variance at 1e-3 and the true integral over [0, 1e-3], a bias of order minimumTime / T (largest for the shortest
            // maturity and the wings: 1 bp at T = 0.1, k = -0.5, which is outside this test); (3) the 5-standard-deviation domain,
            // negligible at these maturities. The limit is 0.5 bp of volatility: a factor of 2.5 over the worst measured error of
            // the 400 x 800 grid, and the 1-2 bp target of the lot.
            var surface = Ssvi();
            var engine = new FdBlackScholesVanillaEngine(MarketOf(new LocalVolatilitySurface(surface)),
                new PdeOptions { TimeSteps = 400, SpaceNodes = 800 });
            var maturities = new[] { 0.25, 0.5, 1.0, 2.0, 3.0 };
            var moneyness = new[] { -0.3, -0.15, 0.0, 0.15, 0.3 };
            var worst = 0.0;
            _output.WriteLine("T      k      PDE vol - SSVI vol (bp)");
            foreach (var maturity in maturities)
                foreach (var k in moneyness)
                {
                    var forward = Spot * Math.Exp((Rate - Dividend) * maturity);
                    var strike = forward * Math.Exp(k);
                    var type = k >= 0.0 ? OptionType.Call : OptionType.Put;
                    var price = engine.European(type, strike, maturity).Price;
                    var implied = ImpliedVolatility.Black76(forward, strike, maturity, Math.Exp(-Rate * maturity), price, type);
                    var errorBp = (implied - surface.ImpliedVolatility(maturity, strike)) * 1e4;
                    _output.WriteLine($"{maturity,4:F2} {k,6:F2} {errorBp,10:F3}");
                    worst = Math.Max(worst, Math.Abs(errorBp));
                    Assert.True(Math.Abs(errorBp) <= 0.5, $"T = {maturity}, k = {k}: implied volatility error {errorBp:F3} bp above 0.5 bp");
                }
            _output.WriteLine($"worst |error| {worst:F3} bp over {maturities.Length * moneyness.Length} options");
        }

        [Fact]
        public void SsviSurface_PdeRepricingConvergesWithTheGrid()
        {
            // Same repricing at three grid sizes for one short-dated wing option and one long-dated at-the-money one. The coarse grid
            // (50 x 100) is visibly off (measured 2.6 bp and 5.1 bp), the finest (800 x 1600) is below 0.3 bp (measured 0.18 and
            // 0.02). The errors are not monotone in between: the grid error and the bias of the time floor (see the test above)
            // have opposite signs for the short-dated wing, and the 200 x 400 grid happens to cancel them (0.02 bp).
            var surface = Ssvi();
            var cases = new[] { (maturity: 0.25, k: -0.3), (maturity: 3.0, k: 0.0) };
            foreach (var (maturity, k) in cases)
            {
                var forward = Spot * Math.Exp((Rate - Dividend) * maturity);
                var strike = forward * Math.Exp(k);
                var type = k >= 0.0 ? OptionType.Call : OptionType.Put;
                var errors = new double[3];
                var sizes = new[] { (50, 100), (200, 400), (800, 1600) };
                for (var i = 0; i < sizes.Length; i++)
                {
                    var engine = new FdBlackScholesVanillaEngine(MarketOf(new LocalVolatilitySurface(surface)),
                        new PdeOptions { TimeSteps = sizes[i].Item1, SpaceNodes = sizes[i].Item2 });
                    var price = engine.European(type, strike, maturity).Price;
                    var implied = ImpliedVolatility.Black76(forward, strike, maturity, Math.Exp(-Rate * maturity), price, type);
                    errors[i] = Math.Abs(implied - surface.ImpliedVolatility(maturity, strike)) * 1e4;
                }
                _output.WriteLine($"T = {maturity}, k = {k}: error (bp) on 50x100, 200x400, 800x1600: {errors[0]:F3}, {errors[1]:F3}, {errors[2]:F3}");
                Assert.True(errors[2] < 0.3, $"T = {maturity}, k = {k}: finest grid error {errors[2]:F3} bp");
                Assert.True(errors[0] > 1.0 && errors[1] < 1.0,
                    $"T = {maturity}, k = {k}: errors {errors[0]:F3}, {errors[1]:F3}, {errors[2]:F3} bp: the coarse grid should be above 1 bp and the medium one below 1 bp (measured 0.02 and 0.46)");
            }
        }

        [Fact]
        public void BarrierInOutParity_HoldsUnderTheSsviLocalVolatility()
        {
            // With a local volatility the closed forms are gone, but a continuous up-and-out plus up-and-in call (no rebate) is the
            // European call exactly, which the engine computes separately (knock-in by rolling the vanilla value at the barrier).
            // A 5e-4 tolerance on a price of order 5 (the default barrier tolerance of the engine tests is 8e-4 per leg).
            var local = new LocalVolatilitySurface(Ssvi());
            var options = new PdeOptions { TimeSteps = 400, SpaceNodes = 800 };
            var market = MarketOf(local);
            var vanilla = new FdBlackScholesVanillaEngine(market, options).European(OptionType.Call, 100.0, 1.0).Price;
            var barrier = new FdBlackScholesBarrierEngine(market, options);
            var knockOut = barrier.Price(OptionType.Call, 100.0, BarrierType.UpOut, 125.0, 0.0, 1.0).Price;
            var knockIn = barrier.Price(OptionType.Call, 100.0, BarrierType.UpIn, 125.0, 0.0, 1.0).Price;
            _output.WriteLine($"vanilla {vanilla:F5}, up-and-out {knockOut:F5}, up-and-in {knockIn:F5}, parity gap {knockOut + knockIn - vanilla:E2}");
            Assert.InRange(knockOut, 0.0, vanilla);
            Approx.Close(vanilla, knockOut + knockIn, 5e-4, "up-and-out + up-and-in vs vanilla");
        }
    }
}
