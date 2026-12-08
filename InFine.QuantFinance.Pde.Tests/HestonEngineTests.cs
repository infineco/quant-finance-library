using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// <see cref="FdHestonVanillaEngine"/>: European prices against the COS pricer of ClosedForm (4096 terms, an independent
    /// method that agrees with QuantLib's <c>AnalyticHestonEngine</c> to 1e-8 on these cases), convergence in space and in
    /// time of each scheme, American and Bermudan structure, Greeks against finite differences of the COS price, and
    /// QuantLib 1.44 <c>FdHestonVanillaEngine</c> at equal and at fine grids.
    /// </summary>
    public class HestonEngineTests
    {
        private const double Spot = 100.0;

        /// <summary>Strike, days, rate, yield and the Heston parameters of the test sets; maturity is days / 365.</summary>
        private sealed record HestonCase(HestonParameters Parameters, double Strike, int Days, double Rate, double Yield)
        {
            public double Maturity => Days / 365.0;
        }

        // The sets (Feller ratio 2 kappa theta / xi^2 in the comment). B is the stress case: the variance sits at 0 for a
        // large part of the time, the solution is not smooth there and every finite-difference scheme converges slowly.
        private static readonly Dictionary<string, HestonCase> Sets = new Dictionary<string, HestonCase>
        {
            ["A"] = new HestonCase(new HestonParameters(0.04, 2.0, 0.04, 0.30, -0.7), 100.0, 365, 0.03, 0.01), // 1.8
            ["B"] = new HestonCase(new HestonParameters(0.04, 1.0, 0.04, 1.00, -0.5), 100.0, 365, 0.03, 0.01), // 0.08
            ["C"] = new HestonCase(new HestonParameters(0.09, 1.5, 0.06, 0.60, -0.9), 90.0, 730, 0.02, 0.00), // 0.5, rho = -0.9
            ["D"] = new HestonCase(new HestonParameters(0.04, 1.5, 0.05, 0.40, 0.5), 110.0, 91, 0.03, 0.01), // 0.94, rho > 0
            ["E"] = new HestonCase(new HestonParameters(0.06, 3.0, 0.06, 0.50, -0.9), 100.0, 365, 0.03, 0.01), // 1.44, rho = -0.9
            ["F"] = new HestonCase(new HestonParameters(0.04, 1.0, 0.04, 0.50, -0.6), 100.0, 365, 0.03, 0.01), // 0.32
            ["G"] = new HestonCase(new HestonParameters(0.01, 2.0, 0.09, 0.80, -0.7), 95.0, 182, 0.03, 0.00), // 0.56, v0 << theta
            ["H"] = new HestonCase(new HestonParameters(0.04, 2.0, 0.04, 0.30, -0.7), 90.0, 365, 0.01, 0.06), // 1.8, q > r
        };

        private static FdHestonVanillaEngine Engine(HestonCase c, int steps, int nodes, int varianceNodes,
            HestonAdiScheme scheme = HestonAdiScheme.ModifiedCraigSneyd, int damping = 2) =>
            new FdHestonVanillaEngine(Spot, c.Parameters, c.Rate, c.Yield, new FdHestonOptions
            {
                TimeSteps = steps,
                SpaceNodes = nodes,
                VarianceNodes = varianceNodes,
                Scheme = scheme,
                DampingSteps = damping,
            });

        private static double Cos(HestonCase c, OptionType type, double spot = Spot, HestonParameters? parameters = null) =>
            Heston.Price(type, spot * Math.Exp((c.Rate - c.Yield) * c.Maturity), c.Strike, Math.Exp(-c.Rate * c.Maturity),
                c.Maturity, parameters ?? c.Parameters, 4096);

        private static double Error(HestonCase c, OptionType type, int steps, int nodes, int varianceNodes,
            HestonAdiScheme scheme = HestonAdiScheme.ModifiedCraigSneyd) =>
            Math.Abs(Engine(c, steps, nodes, varianceNodes, scheme).European(type, c.Strike, c.Maturity).Price - Cos(c, type));

        // 100 time steps, 400 spot nodes, 100 variance nodes (about 0.2 s). Measured |error| against COS, worst of call and put:
        // A 3.0e-4, B 9.1e-3, C 1.0e-3, D 8.8e-5, E 3.9e-4, F 1.2e-3, G 6.2e-4; the tolerance is about 1.5 times that, so it
        // catches a regression of the scheme but does not pretend to a precision the grid does not have. The Feller-violated
        // set B (ratio 0.08) is 0.14% of the price off at this grid: see ErrorFallsWhenTheGridIsRefined.
        [Theory]
        [InlineData("A", 5e-4)]
        [InlineData("B", 1.4e-2)]
        [InlineData("C", 1.5e-3)]
        [InlineData("D", 1.5e-4)]
        [InlineData("E", 6e-4)]
        [InlineData("F", 2e-3)]
        [InlineData("G", 1e-3)]
        public void EuropeanMatchesCosOnAModerateGrid(string name, double tolerance)
        {
            var c = Sets[name];
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
            {
                var actual = Engine(c, 100, 400, 100).European(type, c.Strike, c.Maturity).Price;
                Approx.Close(Cos(c, type), actual, tolerance, $"set {name} {type}");
            }
        }

        // Measured |error| of the call against COS, (time steps, spot nodes, variance nodes) doubling each time:
        //   (50, 200, 50)  (100, 400, 100)  (200, 800, 200)
        // A 1.2e-3          3.0e-4           7.8e-5     second order: ratio 4
        // D 3.4e-4          8.8e-5           2.2e-5
        // E 1.6e-3          3.9e-4           1.0e-4
        // F 3.4e-3          1.2e-3           5.2e-4     Feller ratio 0.32: order about 1.2
        // G 1.7e-3          6.2e-4           3.2e-4     (v0 << theta, ratio 0.56): order about 1
        // B 1.5e-2          9.1e-3           6.9e-3     Feller ratio 0.08: order about 0.4, the variance boundary dominates
        [Theory]
        [InlineData("A", 3.2, 1.5e-4)]
        [InlineData("E", 3.2, 1.5e-4)]
        [InlineData("F", 1.8, 7e-4)]
        [InlineData("G", 1.5, 4.5e-4)]
        [InlineData("B", 1.2, 8e-3)]
        public void ErrorFallsWhenTheGridIsRefined(string name, double minimumRatio, double fineTolerance)
        {
            var c = Sets[name];
            var coarse = Error(c, OptionType.Call, 50, 200, 50);
            var medium = Error(c, OptionType.Call, 100, 400, 100);
            var fine = Error(c, OptionType.Call, 200, 800, 200);
            Assert.True(coarse / medium >= minimumRatio, $"set {name}: error ratio {coarse / medium:F2} between the coarse ({coarse:E2}) and medium ({medium:E2}) grids, expected at least {minimumRatio}");
            Assert.True(medium / fine >= minimumRatio, $"set {name}: error ratio {medium / fine:F2} between the medium ({medium:E2}) and fine ({fine:E2}) grids, expected at least {minimumRatio}");
            Assert.True(fine <= fineTolerance, $"set {name}: error {fine:E2} on the fine grid, tolerance {fineTolerance:E2}");
        }

        [Theory]
        [InlineData(HestonAdiScheme.ModifiedCraigSneyd, 3.0, 5.5)]
        [InlineData(HestonAdiScheme.HundsdorferVerwer, 3.0, 5.5)]
        [InlineData(HestonAdiScheme.CraigSneyd, 3.0, 5.5)]
        [InlineData(HestonAdiScheme.Douglas, 1.4, 3.0)]
        public void TimeOrderOfEachScheme(HestonAdiScheme scheme, double minimumRatio, double maximumRatio)
        {
            // Set E (rho = -0.9, the hardest mixed derivative) on a fixed 200 x 50 grid, error of the price against the
            // same grid with 1600 steps (so that the space error cancels). Halving the step divides the error of a second
            // order scheme by 4 (measured 3.4 to 3.8 between 25, 50 and 100 steps for the three second-order schemes, with
            // errors of 1.4e-3, 4.1e-4 and 1.1e-4 for the modified Craig-Sneyd scheme); the Douglas scheme is first order
            // with a correlation (measured ratio 1.8 and 1.95, errors 3.5e-3, 2.0e-3, 1.0e-3).
            var c = Sets["E"];
            double Price(int steps) => Engine(c, steps, 200, 50, scheme).European(OptionType.Call, c.Strike, c.Maturity).Price;
            var reference = Price(1600);
            var e25 = Math.Abs(Price(25) - reference);
            var e50 = Math.Abs(Price(50) - reference);
            var e100 = Math.Abs(Price(100) - reference);
            Assert.InRange(e25 / e50, minimumRatio, maximumRatio);
            Assert.InRange(e50 / e100, minimumRatio, maximumRatio);
        }

        [Fact]
        public void ZeroVolatilityOfVarianceIsBlackScholes()
        {
            // xi = 0 and v0 = theta: constant variance, the Black-Scholes price with volatility sqrt(v0), which has a closed form.
            var parameters = new HestonParameters(0.04, 1.5, 0.04, 0.0, 0.0);
            var engine = new FdHestonVanillaEngine(Spot, parameters, 0.03, 0.01, new FdHestonOptions { TimeSteps = 100, SpaceNodes = 400, VarianceNodes = 20 });
            foreach (var strike in new[] { 80.0, 100.0, 120.0 })
                foreach (var type in new[] { OptionType.Call, OptionType.Put })
                {
                    var result = engine.European(type, strike, 1.0);
                    var expected = BlackScholes.Greeks(type, Spot, strike, 1.0, 0.03, 0.01, 0.2);
                    // measured errors (400 spot nodes, the same space error as the one-dimensional engine): price 7e-5 to 2.8e-4,
                    // delta at most 1.6e-5, gamma at most 7.7e-7
                    Approx.Close(expected.Price, result.Price, 4e-4, $"{type} K={strike} price");
                    Approx.Close(expected.Delta, result.Delta, 5e-5, $"{type} K={strike} delta");
                    Approx.Close(expected.Gamma, result.Gamma, 3e-6, $"{type} K={strike} gamma");
                }
        }

        [Fact]
        public void PutCallParityHolds()
        {
            // C - P = S exp(-qT) - K exp(-rT) is linear in S, which the scheme reproduces up to its space error.
            var c = Sets["C"];
            var engine = Engine(c, 100, 400, 100);
            var call = engine.European(OptionType.Call, c.Strike, c.Maturity).Price;
            var put = engine.European(OptionType.Put, c.Strike, c.Maturity).Price;
            var expected = Spot * Math.Exp(-c.Yield * c.Maturity) - c.Strike * Math.Exp(-c.Rate * c.Maturity);
            Approx.Close(expected, call - put, 1e-4, "C - P"); // measured 2.6e-5
        }

        [Theory]
        [InlineData("A", 1e-4, 1e-5, 1e-3)]
        [InlineData("C", 1e-4, 1e-5, 3e-3)]
        [InlineData("E", 1e-4, 1e-5, 1.5e-3)]
        public void GreeksMatchFiniteDifferencesOfTheCosPrice(string name, double deltaTolerance, double gammaTolerance, double vegaTolerance)
        {
            // delta and gamma: central differences of the COS price in the spot with h = 0.5 (error O(h^2) ~ 1e-7 on delta
            // and gamma); vega = 2 sqrt(v0) dV/dv0: central difference with h = 1e-4 in v0. Measured errors of the engine
            // on the moderate grid (100 steps, 400 x 100 nodes): delta 2.3e-5 / 2.4e-5 / 6.2e-6, gamma 1.9e-6 / 1.4e-7 /
            // 2.3e-6, vega 4.3e-4 / 1.3e-3 / 5.9e-4 on sets A / C / E (vega is 12 to 16): the tolerances are 2 to 4 times those.
            var c = Sets[name];
            var result = Engine(c, 100, 400, 100).European(OptionType.Call, c.Strike, c.Maturity);
            const double h = 0.5;
            var up = Cos(c, OptionType.Call, Spot + h);
            var mid = Cos(c, OptionType.Call);
            var down = Cos(c, OptionType.Call, Spot - h);
            Approx.Close((up - down) / (2.0 * h), result.Delta, deltaTolerance, "delta");
            Approx.Close((up - 2.0 * mid + down) / (h * h), result.Gamma, gammaTolerance, "gamma");
            const double hv = 1e-4;
            var p = c.Parameters;
            var vUp = Cos(c, OptionType.Call, Spot, p with { V0 = p.V0 + hv });
            var vDown = Cos(c, OptionType.Call, Spot, p with { V0 = p.V0 - hv });
            var vega = 2.0 * Math.Sqrt(p.V0) * (vUp - vDown) / (2.0 * hv);
            Approx.Close(vega, result.Vega, vegaTolerance, "vega");
            Approx.Close(result.VarianceSensitivity * 2.0 * Math.Sqrt(p.V0), result.Vega, 1e-12, "vega definition");
        }

        [Theory]
        [InlineData("A")]
        [InlineData("C")]
        [InlineData("F")]
        [InlineData("G")]
        public void AmericanPutDominatesEuropeanPutAndIntrinsicValue(string name)
        {
            var c = Sets[name];
            var engine = Engine(c, 100, 200, 50);
            var american = engine.American(OptionType.Put, c.Strike, c.Maturity);
            var european = engine.European(OptionType.Put, c.Strike, c.Maturity);
            Assert.True(american.Price >= european.Price, $"American {american.Price} below European {european.Price}");
            Assert.True(american.Price >= Math.Max(c.Strike - Spot, 0.0), "below intrinsic value");
            Assert.True(american.Price > european.Price + 1e-3, "the early-exercise premium should be visible on these cases");
            // exercise value everywhere on the grid
            var spots = american.Spots;
            var values = american.Values;
            for (var j = 0; j < american.Variances.Length; j++)
                for (var i = 0; i < spots.Length; i++)
                    Assert.True(values[j * spots.Length + i] >= Math.Max(c.Strike - spots[i], 0.0) - 1e-12, $"node ({i}, {j}) below the exercise value");
        }

        [Fact]
        public void AmericanCallWithoutAdvantageToExerciseEqualsTheEuropeanCall()
        {
            // r >= q: early exercise of a call is never optimal, so the prices agree up to the discretisation noise of the
            // projection.
            var c = Sets["A"];
            var engine = Engine(c, 100, 200, 50);
            var american = engine.American(OptionType.Call, c.Strike, c.Maturity);
            var european = engine.European(OptionType.Call, c.Strike, c.Maturity);
            // measured difference 1e-7: the projection binds at a few deep in-the-money nodes far from the spot
            Approx.Close(european.Price, american.Price, 1e-6, "price");
            Approx.Close(european.Delta, american.Delta, 1e-6, "delta");
        }

        [Fact]
        public void AmericanCallWithHighYieldHasAnEarlyExercisePremium()
        {
            var c = Sets["H"];
            var engine = Engine(c, 100, 200, 50);
            var american = engine.American(OptionType.Call, c.Strike, c.Maturity).Price;
            var european = engine.European(OptionType.Call, c.Strike, c.Maturity).Price;
            Assert.True(american > european + 0.5, $"American {american}, European {european}");
        }

        [Fact]
        public void BermudanLiesBetweenEuropeanAndAmericanAndConvergesToAmerican()
        {
            var c = Sets["C"];
            var engine = Engine(c, 400, 200, 50);
            var european = engine.European(OptionType.Put, c.Strike, c.Maturity).Price;
            var american = engine.American(OptionType.Put, c.Strike, c.Maturity).Price;
            double Bermudan(int dates)
            {
                var times = new double[dates];
                for (var k = 0; k < dates; k++) times[k] = c.Maturity * (k + 1) / dates;
                return engine.Bermudan(OptionType.Put, c.Strike, c.Maturity, times).Price;
            }
            var atMaturity = Bermudan(1);
            var quarterly = Bermudan(8);
            var monthly = Bermudan(24);
            var weekly = Bermudan(100);
            Approx.Close(european, atMaturity, 1e-12, "a single exercise date at maturity is the European option");
            Assert.True(european < quarterly && quarterly < monthly && monthly < weekly && weekly < american,
                $"{european} {quarterly} {monthly} {weekly} {american}");
            // 100 exercise dates over 2 years: measured prices 7.6308 (1), 7.9296 (8), 7.9543 (24), 7.9619 (100) against 7.9664
            // for the American option (the gap closes like 1 / dates)
            Approx.Close(american, weekly, 1e-2, "100 dates vs American");
        }

        [Fact]
        public void EarlyExerciseAtTimeZeroIsTheIntrinsicFloor()
        {
            var c = Sets["A"];
            var engine = Engine(c, 100, 200, 50);
            var deepInTheMoney = Engine(c, 100, 200, 50).Bermudan(OptionType.Put, 160.0, 1.0, new[] { 0.0, 1.0 });
            Assert.True(deepInTheMoney.Price >= 60.0 - 1e-9, $"{deepInTheMoney.Price}");
            Assert.True(engine.European(OptionType.Put, 160.0, 1.0).Price < deepInTheMoney.Price + 1e-9);
        }

        [Fact]
        public void TheStepDoesNotAllocateOnceTheGridsAreBuilt()
        {
            // The per-step work uses arrays allocated up front: going from 100 to 1100 time steps must not add allocations
            // beyond the (tiny) time grid, whereas 1000 extra steps of a single 200 x 50 array would be 1000 x 80 kB.
            var c = Sets["A"];
            long Allocated(int steps)
            {
                var engine = Engine(c, steps, 200, 50);
                engine.European(OptionType.Put, c.Strike, c.Maturity); // warm up (JIT, static state)
                var before = GC.GetAllocatedBytesForCurrentThread();
                engine.European(OptionType.Put, c.Strike, c.Maturity);
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }
            var small = Allocated(100);
            var large = Allocated(1100);
            Assert.True(large - small < 200_000, $"1000 more steps allocated {large - small} bytes more (100 steps: {small})");
        }

        [Fact]
        public void ValueAtReadsTheSolutionAndRejectsPointsOutsideTheGrid()
        {
            var c = Sets["A"];
            var result = Engine(c, 100, 200, 50).European(OptionType.Call, c.Strike, c.Maturity);
            Assert.Equal(result.Price, result.ValueAt(Spot, c.Parameters.V0), 12);
            Assert.Equal(200 * 50, result.Values.Length);
            Assert.Equal(200, result.Spots.Length);
            Assert.Equal(50, result.Variances.Length);
            Assert.Equal(0.0, result.Variances[0]);
            // a higher variance is worth more for a call
            Assert.True(result.ValueAt(Spot, 0.08) > result.ValueAt(Spot, 0.04));
            Assert.Throws<ArgumentOutOfRangeException>(() => result.ValueAt(1e-3, 0.04));
            Assert.Throws<ArgumentOutOfRangeException>(() => result.ValueAt(Spot, -0.01));
            Assert.Throws<ArgumentOutOfRangeException>(() => result.ValueAt(Spot, 1e3));
        }

        [Fact]
        public void TimeDependentRatesAreIntegratedOverEachStep()
        {
            // A rate curve that is the flat 3% in disguise (an IRateFunction with a non-trivial Integral) gives the same price.
            var c = Sets["A"];
            var flat = Engine(c, 100, 200, 50).European(OptionType.Call, c.Strike, c.Maturity).Price;
            var viaFunction = new FdHestonVanillaEngine(Spot, c.Parameters, new FlatRate(c.Rate), new FlatRate(c.Yield),
                new FdHestonOptions { TimeSteps = 100, SpaceNodes = 200, VarianceNodes = 50 })
                .European(OptionType.Call, c.Strike, c.Maturity).Price;
            Approx.Close(flat, viaFunction, 1e-12, "same price");
            // a downward-sloping curve with the same average (3% over the year) changes the price by less than 1e-2 but not by 0
            var sloped = new SlopedRate(0.05, 0.01);
            var withSlope = new FdHestonVanillaEngine(Spot, c.Parameters, sloped, new FlatRate(c.Yield),
                new FdHestonOptions { TimeSteps = 100, SpaceNodes = 200, VarianceNodes = 50 })
                .European(OptionType.Call, c.Strike, c.Maturity).Price;
            Assert.True(Math.Abs(withSlope - flat) > 1e-6 && Math.Abs(withSlope - flat) < 5e-2);
        }

        private sealed class SlopedRate : IRateFunction
        {
            private readonly double _start;
            private readonly double _end;

            public SlopedRate(double start, double end)
            {
                _start = start;
                _end = end;
            }

            public double Rate(double t) => _start + (_end - _start) * t;

            public double Integral(double t0, double t1) => _start * (t1 - t0) + 0.5 * (_end - _start) * (t1 * t1 - t0 * t0);
        }

        [Fact]
        public void InvalidArgumentsAreRejected()
        {
            var good = new HestonParameters(0.04, 1.0, 0.04, 0.3, -0.5);
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdHestonVanillaEngine(0.0, good, 0.0, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdHestonVanillaEngine(100.0, good with { Kappa = 0.0 }, 0.0, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdHestonVanillaEngine(100.0, good with { Rho = 1.5 }, 0.0, 0.0));
            Assert.Throws<ArgumentNullException>(() => new FdHestonVanillaEngine(100.0, good, null!, new FlatRate(0.0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdHestonVanillaEngine(100.0, good, 0.0, 0.0, new FdHestonOptions { VarianceNodes = 4 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdHestonVanillaEngine(100.0, good, 0.0, 0.0, new FdHestonOptions { Theta = 0.2 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdHestonVanillaEngine(100.0, good, 0.0, 0.0,
                new FdHestonOptions { Scheme = HestonAdiScheme.Douglas, Theta = 0.4 }));
            var engine = new FdHestonVanillaEngine(100.0, good, 0.0, 0.0);
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.European(OptionType.Call, 0.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.European(OptionType.Call, 100.0, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Bermudan(OptionType.Call, 100.0, 1.0, new[] { 1.5 }));
        }

        // ---------------------------------------------------------------------------------------------------------------
        // QuantLib 1.44 FdHestonVanillaEngine. Values computed with Python QuantLib 1.44, valuation date 2025-01-02,
        // Actual/365 Fixed, flat curves, HestonProcess(rates, yields, spot 100, v0, kappa, theta, xi, rho) in a HestonModel,
        // ql.FdHestonVanillaEngine(model, tGrid, xGrid, vGrid, dampingSteps = 2, ql.FdmSchemeDesc.ModifiedCraigSneyd()),
        // AmericanExercise(valuation, expiry) / EuropeanExercise(expiry) with expiry = valuation + days, so T = days / 365.
        // The two engines use different meshes (QuantLib's variance mesh follows the CIR quantiles), so they are two
        // discretisations of the same equation: the comparison tolerances reflect the spatial error of each.
        // ---------------------------------------------------------------------------------------------------------------

        // (100 steps, 200 x 100 nodes): European and American price of QuantLib. Measured InFine - QuantLib: European
        // -8.9e-4 (A), -1.1e-3 (C), -1.2e-3 (F), -1.9e-4 (G), -2.0e-3 (H); American +2.1e-4, +4.1e-4, -2.5e-4, +6.7e-4,
        // +7.0e-4. QuantLib's own error against the COS price at this grid is of the same size (1e-3 to 5e-3), so the
        // tolerances are 3e-3 (European, whose error is dominated by the space grids) and 1e-3 (American, where the
        // O(dt) error of the exercise projection is common to both engines and cancels to first order).
        [Theory]
        [InlineData("A", -1, 6.63914248, 6.84566527)]
        [InlineData("C", -1, 7.63195283, 7.96175610)]
        [InlineData("F", -1, 5.99414058, 6.19704810)]
        [InlineData("G", -1, 2.81430367, 2.85024679)]
        [InlineData("H", 1, 10.08852807, 11.52519411)]
        public void MatchesQuantLibFiniteDifferencesAtEqualGrids(string name, int sign, double europeanQuantLib, double americanQuantLib)
        {
            var c = Sets[name];
            var type = sign > 0 ? OptionType.Call : OptionType.Put;
            var engine = Engine(c, 100, 200, 100);
            Approx.Close(europeanQuantLib, engine.European(type, c.Strike, c.Maturity).Price, 3e-3, $"{name} European");
            Approx.Close(americanQuantLib, engine.American(type, c.Strike, c.Maturity).Price, 1e-3, $"{name} American");
        }

        // American prices at 800 spot x 200 variance nodes with 200 and 400 steps (about 5 s each case), and the time
        // Richardson limit 2 P(400) - P(200) of each engine. Measured InFine - QuantLib at 200 steps / 400 steps / limit:
        // A +1.7e-4 / +1.7e-4 / +1.7e-4, C -2.9e-4 / -3.3e-5 / +2.2e-4, H +2.3e-4 / +1.3e-4 / +2.7e-5 (F and G, run in the
        // parity tool, at most 5.1e-4). Both engines still have a spatial error of a few 1e-4 at this grid (QuantLib's
        // European price is 3e-4 away from COS on C), hence the tolerances of 7e-4 for the prices and 1e-3 for the limit.
        [Theory]
        [InlineData("A", -1, 6.84826306, 6.84910301)]
        [InlineData("C", -1, 7.96658310, 7.96791480)]
        [InlineData("H", 1, 11.53120547, 11.53383930)]
        public void MatchesQuantLibFiniteDifferencesAtAFineGridAndInTheTimeRichardsonLimit(string name, int sign,
            double quantLib200, double quantLib400)
        {
            var c = Sets[name];
            var type = sign > 0 ? OptionType.Call : OptionType.Put;
            var ours200 = Engine(c, 200, 800, 200).American(type, c.Strike, c.Maturity).Price;
            var ours400 = Engine(c, 400, 800, 200).American(type, c.Strike, c.Maturity).Price;
            Approx.Close(quantLib200, ours200, 7e-4, $"{name} American, 200 steps");
            Approx.Close(quantLib400, ours400, 7e-4, $"{name} American, 400 steps");
            Approx.Close(2.0 * quantLib400 - quantLib200, 2.0 * ours400 - ours200, 1e-3, $"{name} American Richardson limit");
        }
    }
}
