using System;
using InFine.QuantFinance.ClosedForm;
using Xunit;
using static InFine.QuantFinance.Volatility.Tests.TestHelpers;

namespace InFine.QuantFinance.Volatility.Tests
{
    /// <summary>
    /// Dupire local volatility in total-variance form (Gatheral eq. 1.10) on SSVI and SVI surfaces: the time derivative
    /// of the surface, the formula against Dupire's call-price form computed by finite differences of Black prices,
    /// the monotone-cubic ATM curve, the floors, and a QuantLib cross-check.
    /// </summary>
    public class LocalVolatilityTests
    {
        const double Spot = 100.0, Rate = 0.03, Dividend = 0.015;

        // eta (1 + |rho|) = 1.26 <= 2 and gamma in (0, 1/2]: free of static arbitrage by eq. (4.5) with the increasing thetas below.
        static readonly SsviParameters Parameters = new SsviParameters(-0.4, 0.9, 0.4);
        static readonly double[] Pillars = { 182.0 / 365, 1.0, 2.0, 3.0 };
        static readonly double[] Thetas = { 0.02, 0.045, 0.10, 0.17 };

        /// <summary>F(t) = S exp((r - q) t).</summary>
        sealed class CarryForward : IForwardCurve
        {
            public double Forward(double t) => Spot * Math.Exp((Rate - Dividend) * t);
        }

        static SsviVolatilitySurface Ssvi(SsviThetaInterpolation interpolation = SsviThetaInterpolation.Linear) =>
            new SsviVolatilitySurface(new CarryForward(), Parameters, Pillars, Thetas, interpolation);

        /// <summary>Surface that does not depend on k: w(t, k) = variance(t); relies on the default finite-difference dw/dt.</summary>
        sealed class TermStructureSurface : VolatilitySurface
        {
            readonly Func<double, double> _variance;
            public TermStructureSurface(IForwardCurve forwards, Func<double, double> variance) : base(forwards) { _variance = variance; }
            public override ITotalVarianceSlice Slice(double t) => new FlatSlice(_variance(t));

            readonly struct FlatSlice : ITotalVarianceSlice
            {
                readonly double _w;
                public FlatSlice(double w) { _w = w; }
                public double TotalVariance(double k) => _w;
                public double TotalVarianceDerivative(double k) => 0.0;
                public double TotalVarianceSecondDerivative(double k) => 0.0;
            }
        }

        /// <summary>Delegates the slice to another surface but keeps the default finite-difference dw/dt.</summary>
        sealed class FiniteDifferenceOnly : VolatilitySurface
        {
            readonly VolatilitySurface _inner;
            public FiniteDifferenceOnly(VolatilitySurface inner) : base(inner.Forwards) { _inner = inner; }
            public override ITotalVarianceSlice Slice(double t) => _inner.Slice(t);
        }

        // 5-point central stencils, O(h^4).
        static double First(Func<double, double> f, double x, double h) =>
            (f(x - 2 * h) - 8 * f(x - h) + 8 * f(x + h) - f(x + 2 * h)) / (12 * h);

        static double Second(Func<double, double> f, double x, double h) =>
            (-f(x - 2 * h) + 16 * f(x - h) - 30 * f(x) + 16 * f(x + h) - f(x + 2 * h)) / (12 * h * h);

        [Fact]
        public void FlatSurfaceHasLocalVolatilityEqualToImpliedVolatility()
        {
            // w = sigma^2 t: dw/dt = sigma^2 and the denominator is exactly 1 (w_k = w_kk = 0). The default dw/dt is a
            // central difference of a linear function: exact up to rounding (about 1e-16 w / h = 1e-12 relative).
            const double sigma = 0.23;
            var local = new LocalVolatilitySurface(new TermStructureSurface(new CarryForward(), t => sigma * sigma * t));
            foreach (double t in new[] { 0.01, 0.3, 1.0, 7.0 })
            {
                foreach (double level in new[] { 20.0, 100.0, 450.0 })
                    Close(sigma, local.LocalVolatility(t, level), 1e-9, 0, $"flat sigma_loc({t}, {level})");
                var e = local.Evaluate(t, 0.7);
                Assert.True(e.IsRegular);
                Close(1.0, e.Denominator, 1e-15, 0, "denominator");
            }
        }

        [Fact]
        public void TermStructureOnlySurfaceHasLocalVarianceEqualToForwardVariance()
        {
            // w(t) = 0.04 t + 0.01 t^2: sigma_loc^2 = dw/dt = 0.04 + 0.02 t. The central difference of a quadratic is
            // exact, so the error is rounding only (1e-12 relative).
            var local = new LocalVolatilitySurface(new TermStructureSurface(new CarryForward(), t => 0.04 * t + 0.01 * t * t));
            foreach (double t in new[] { 0.05, 0.5, 2.0, 10.0 })
                foreach (double k in new[] { -1.0, 0.0, 0.4 })
                    Close(0.04 + 0.02 * t, local.LocalVariance(t, k), 1e-9, 0, $"sigma_loc^2({t}, {k})");
        }

        [Fact]
        public void SsviThetaDerivativeMatchesFiniteDifferenceForEveryPhiShape()
        {
            // dw/dtheta at fixed k includes phi'(theta); gamma = 0, 1/2, 1 and an interior value cover the power-law family.
            // Central 5-point difference, h = 1e-4 theta: truncation O(h^4) is below 1e-12, rounding about 1e-11.
            foreach (double gamma in new[] { 0.0, 0.2, 0.5, 1.0 })
            {
                var p = new SsviParameters(-0.35, 1.1, gamma);
                foreach (double theta in new[] { 0.01, 0.1, 0.7 })
                    foreach (double k in new[] { -0.8, -0.1, 0.0, 0.3, 1.2 })
                    {
                        double fd = First(th => p.TotalVariance(k, th), theta, 1e-4 * theta);
                        Close(fd, p.TotalVarianceThetaDerivative(k, theta), 1e-8, 1e-12, $"dw/dtheta gamma={gamma} theta={theta} k={k}");
                    }
                // And phi' against a difference of phi.
                Close(First(p.Phi, 0.3, 1e-4), p.PhiDerivative(0.3), 1e-8, 1e-12, $"phi' gamma={gamma}");
            }
        }

        [Theory]
        [InlineData(SsviThetaInterpolation.Linear)]
        [InlineData(SsviThetaInterpolation.MonotoneCubic)]
        public void SsviTimeDerivativeMatchesCentralDifferenceAwayFromPillars(SsviThetaInterpolation interpolation)
        {
            // Away from the pillars w(t, k) is smooth in t (linear theta composed with the SSVI formula, or a cubic).
            // 5-point central difference, h = 1e-3 (the stencil stays at least 0.04 from every pillar): truncation
            // O(h^4 w^(5)) < 1e-10, rounding about 1e-13; tolerance 1e-7 relative to dw/dt.
            var surface = Ssvi(interpolation);
            foreach (double t in new[] { 0.1, 0.3, 0.75, 1.5, 2.5, 4.0 })
                foreach (double k in new[] { -1.0, -0.3, 0.0, 0.2, 0.9 })
                {
                    double fd = First(s => surface.TotalVariance(s, k), t, 1e-3);
                    Close(fd, surface.TotalVarianceTimeDerivative(t, k), 1e-7, 1e-12, $"dw/dt({t}, {k})");
                }
        }

        [Fact]
        public void DefaultFiniteDifferenceFallbackAgreesWithTheAnalyticDerivatives()
        {
            // Default: 2-point central difference with h = 1e-4 t, truncation (h^2 / 6) w''' of order 1e-9 relative on
            // the SSVI surface; exact on the piecewise-linear SVI surface away from a pillar (rounding 1e-12).
            var ssvi = Ssvi();
            var ssviFd = new FiniteDifferenceOnly(ssvi);
            foreach (double t in new[] { 0.1, 0.75, 1.5, 4.0 })
                foreach (double k in new[] { -0.5, 0.0, 0.6 })
                    Close(ssvi.TotalVarianceTimeDerivative(t, k), ssviFd.TotalVarianceTimeDerivative(t, k), 1e-7, 1e-12, $"SSVI fallback ({t}, {k})");

            var svi = new SviVolatilitySurface(new CarryForward(), new[] { 0.25, 1.0, 2.0 }, new[]
            {
                new SviRawParameters(0.005, 0.05, -0.5, 0.02, 0.15),
                new SviRawParameters(0.025, 0.09, -0.45, 0.05, 0.25),
                new SviRawParameters(0.055, 0.11, -0.4, 0.08, 0.3),
            });
            var sviFd = new FiniteDifferenceOnly(svi);
            foreach (double t in new[] { 0.1, 0.6, 1.5, 4.0 })
                foreach (double k in new[] { -0.5, 0.0, 0.6 })
                    Close(svi.TotalVarianceTimeDerivative(t, k), sviFd.TotalVarianceTimeDerivative(t, k), 1e-9, 1e-12, $"SVI fallback ({t}, {k})");

            // At a pillar the analytic SVI derivative is the right derivative; the fallback averages the two sides.
            double right = svi.TotalVarianceTimeDerivative(1.0, 0.1);
            double left = (svi.TotalVariance(1.0, 0.1) - svi.TotalVariance(1.0 - 1e-6, 0.1)) / 1e-6;
            double mean = sviFd.TotalVarianceTimeDerivative(1.0, 0.1);
            Close(0.5 * (left + right), mean, 1e-6, 0, "fallback is the mean of the one-sided slopes at a pillar");
            Assert.NotEqual(left, right, 3);
        }

        [Fact]
        public void LocalLawIsTheAtTheMoneyCurveRightDerivativeAtPillars()
        {
            var linear = Ssvi();
            for (int i = 0; i + 1 < Pillars.Length; i++)
                Close((Thetas[i + 1] - Thetas[i]) / (Pillars[i + 1] - Pillars[i]), linear.AtTheMoneyTotalVarianceDerivative(Pillars[i]), 1e-14, 0, $"right slope at pillar {i}");
            Close(Thetas[0] / Pillars[0], linear.AtTheMoneyTotalVarianceDerivative(0.1), 1e-14, 0, "before the first pillar");
            Close(Thetas[3] / Pillars[3], linear.AtTheMoneyTotalVarianceDerivative(3.0), 1e-14, 0, "at the last pillar");
            Close(Thetas[3] / Pillars[3], linear.AtTheMoneyTotalVarianceDerivative(5.0), 1e-14, 0, "after the last pillar");
            Assert.Throws<ArgumentOutOfRangeException>(() => linear.TotalVarianceTimeDerivative(0.0, 0.0));
        }

        [Fact]
        public void DupireTotalVarianceFormulaMatchesDupireCallPriceFormByFiniteDifferences()
        {
            // Independent reference: Dupire's equation in call prices with a continuous dividend yield,
            //   sigma^2 = (C_T + (r - q) K C_K + q C) / (K^2 C_KK / 2),
            // with C(T, K) = exp(-rT) Black76(F(T), K, sigma_imp(T, K), T) built from the surface's implied
            // volatilities, and C_T, C_K, C_KK by 5-point central differences (O(h^4)).
            // Steps: h_T = 0.01 (the T stencil, +-0.02, never crosses a pillar for the T below), h_K = 0.5 (scale of the
            // smile in K is ~0.2 K sqrt(T) >= 10, so (h/scale)^4 / 90 ~ 1e-8 per derivative order). Rounding of C ~ 1e-15
            // relative gives <= 1e-11 relative on sigma^2. The remaining error is the stencil truncation, bounded here by
            // a relative tolerance of 1e-6 on sigma_loc^2 (measured maximum over the grid, both interpolations: 7.7e-8).
            foreach (var interpolation in new[] { SsviThetaInterpolation.Linear, SsviThetaInterpolation.MonotoneCubic })
            {
                var surface = Ssvi(interpolation);
                Assert.True(surface.SatisfiesSufficientNoArbitrageConditions);
                var local = new LocalVolatilitySurface(surface);
                foreach (double t in new[] { 0.6, 0.75, 1.5, 2.5 })
                    foreach (double strike in new[] { 70.0, 85.0, 100.0, 115.0, 135.0 })
                    {
                        Func<double, double, double> call = (T, K) => surface.Price(OptionType.Call, T, K, Math.Exp(-Rate * T));
                        double ct = First(T => call(T, strike), t, 0.01);
                        double ck = First(K => call(t, K), strike, 0.5);
                        double ckk = Second(K => call(t, K), strike, 0.5);
                        double price = call(t, strike);
                        double reference = (ct + (Rate - Dividend) * strike * ck + Dividend * price) / (0.5 * strike * strike * ckk);

                        var e = local.EvaluateAtLevel(t, strike);
                        Assert.True(e.IsRegular, $"{interpolation} ({t}, {strike}) floored: {e.Flags}");
                        double error = Math.Abs(e.LocalVariance - reference) / reference;
                        Assert.True(error < 1e-6, $"{interpolation} ({t}, {strike}): formula {e.LocalVariance:R} vs call-price form {reference:R} (rel {error:E2})");
                    }
            }
        }

        [Fact]
        public void LevelApiMapsSpotToForwardMoneyness()
        {
            // The (t, level) and (t, k) entry points agree through k = ln(level / F(t)) with a non-constant forward curve.
            var local = new LocalVolatilitySurface(Ssvi());
            foreach (double t in new[] { 0.3, 1.5, 2.5 })
                foreach (double k in new[] { -0.6, 0.0, 0.5 })
                {
                    double level = Spot * Math.Exp((Rate - Dividend) * t) * Math.Exp(k);
                    Close(local.LocalVariance(t, k), local.LocalVarianceAtLevel(t, level), 1e-13, 0, "variance");
                    Close(Math.Sqrt(local.LocalVariance(t, k)), local.LocalVolatility(t, level), 1e-13, 0, "volatility");
                }
            Assert.Throws<ArgumentOutOfRangeException>(() => local.LocalVolatility(1.0, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => local.LocalVolatility(0.0, 100.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => local.LocalVariance(double.NaN, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => local.LocalVariance(1.0, double.PositiveInfinity));
        }

        [Fact]
        public void MonotoneCubicThetaPassesThroughPillarsIsMonotoneAndContinuouslyDifferentiable()
        {
            var cubic = Ssvi(SsviThetaInterpolation.MonotoneCubic);
            Assert.Equal(SsviThetaInterpolation.MonotoneCubic, cubic.Interpolation);
            for (int i = 0; i < Pillars.Length; i++)
                Close(Thetas[i], cubic.AtTheMoneyTotalVariance(Pillars[i]), 1e-15, 0, $"pillar {i}");
            Assert.Equal(0.0, cubic.AtTheMoneyTotalVariance(0.0));

            double previous = 0.0;
            for (int i = 1; i <= 6000; i++)
            {
                double t = 0.001 * i; // up to 6, beyond the last pillar
                double theta = cubic.AtTheMoneyTotalVariance(t);
                Assert.True(theta >= previous, $"theta({t}) = {theta} < {previous}");
                Assert.True(cubic.AtTheMoneyTotalVarianceDerivative(t) >= 0.0);
                previous = theta;
            }

            // C1: the slope just before and just after each pillar agrees (theta'' is bounded, so the gap is O(delta)).
            const double delta = 1e-9;
            foreach (double pillar in Pillars)
            {
                double before = cubic.AtTheMoneyTotalVarianceDerivative(pillar - delta);
                double at = cubic.AtTheMoneyTotalVarianceDerivative(pillar);
                double after = cubic.AtTheMoneyTotalVarianceDerivative(pillar + delta);
                Close(before, after, 1e-6, 1e-9, $"slope across {pillar}");
                Close(at, after, 1e-6, 1e-9, $"slope at {pillar}");
            }

            // The analytic slope is the derivative of the curve (central difference, h = 1e-6, error ~1e-10).
            foreach (double t in new[] { 0.2, 0.7, 1.4, 2.6, 3.5 })
                Close(CentralDifferences(cubic.AtTheMoneyTotalVariance, t, 1e-6).First, cubic.AtTheMoneyTotalVarianceDerivative(t), 1e-6, 1e-9, $"theta'({t})");
        }

        [Fact]
        public void MonotoneCubicThetaReproducesLinearDataAndKeepsPlateausFlat()
        {
            // Collinear data through the origin: Bessel slopes equal the secant, so the cubic is the straight line,
            // extrapolation included (this is the flat-ATM-volatility surface).
            double[] t = { 0.5, 1.0, 2.0 };
            double[] line = { 0.02, 0.04, 0.08 };
            var straight = new SsviVolatilitySurface(new CarryForward(), Parameters, t, line, SsviThetaInterpolation.MonotoneCubic);
            foreach (double x in new[] { 0.1, 0.5, 0.8, 1.7, 3.0, 5.0 })
                Close(0.04 * x, straight.AtTheMoneyTotalVariance(x), 1e-14, 0, $"line at {x}");

            // A plateau (equal thetas) stays exactly flat: the filter sets both end slopes to zero, so the cubic does not overshoot.
            var plateau = new SsviVolatilitySurface(new CarryForward(), Parameters, new[] { 0.5, 1.0, 2.0, 3.0 },
                new[] { 0.02, 0.05, 0.05, 0.1 }, SsviThetaInterpolation.MonotoneCubic);
            foreach (double x in new[] { 1.0, 1.3, 1.9, 2.0 })
                Close(0.05, plateau.AtTheMoneyTotalVariance(x), 1e-15, 0, $"plateau at {x}");
            Assert.True(plateau.IsAtTheMoneyVarianceNonDecreasing);
        }

        [Fact]
        public void DefaultInterpolationIsLinearAndUnchanged()
        {
            var defaulted = new SsviVolatilitySurface(new CarryForward(), Parameters, Pillars, Thetas);
            Assert.Equal(SsviThetaInterpolation.Linear, defaulted.Interpolation);
            double lambda = (1.5 - 1.0) / (2.0 - 1.0);
            Close(Thetas[1] + lambda * (Thetas[2] - Thetas[1]), defaulted.AtTheMoneyTotalVariance(1.5), 1e-15, 0, "linear theta");
            Close(Thetas[0] * 0.2 / Pillars[0], defaulted.AtTheMoneyTotalVariance(0.2), 1e-15, 0, "before the first pillar");
            Close(Thetas[3] * 4.0 / Pillars[3], defaulted.AtTheMoneyTotalVariance(4.0), 1e-15, 0, "after the last pillar");
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new SsviVolatilitySurface(new CarryForward(), Parameters, Pillars, Thetas, (SsviThetaInterpolation)7));
        }

        [Fact]
        public void LocalVolatilityIsContinuousAcrossPillarsWithTheCubicAndJumpsWithTheLinearDefault()
        {
            const double delta = 1e-7;
            var linear = new LocalVolatilitySurface(Ssvi());
            var cubic = new LocalVolatilitySurface(Ssvi(SsviThetaInterpolation.MonotoneCubic));
            foreach (double pillar in new[] { 1.0, 2.0 })
                foreach (double strike in new[] { 80.0, 100.0, 120.0 })
                {
                    double forward = Spot * Math.Exp((Rate - Dividend) * pillar);
                    double k = Math.Log(strike / forward);
                    double cubicJump = Math.Abs(cubic.LocalVariance(pillar + delta, k) - cubic.LocalVariance(pillar - delta, k));
                    double linearJump = Math.Abs(linear.LocalVariance(pillar + delta, k) - linear.LocalVariance(pillar - delta, k));
                    // The moneyness is held fixed, so the only change over 2 delta is O(delta) (derivatives are bounded).
                    Assert.True(cubicJump < 1e-5, $"cubic jump {cubicJump:E2} at {pillar}, K={strike}");
                    // Linear theta: the slope theta' changes from 0.0499 to 0.055 at T=1 and from 0.055 to 0.07 at T=2,
                    // a 10% / 27% jump of a local variance near 0.04-0.06.
                    Assert.True(linearJump > 2e-3, $"linear jump {linearJump:E2} at {pillar}, K={strike}");
                }
        }

        [Fact]
        public void ButterflyArbitrageIsFlooredAndFlagged()
        {
            // Vogt's slice (Gatheral-Jacquier Example 3.1) has g(k) < 0 near the money on the right. One pillar at T = 1,
            // flat implied volatility at fixed k outside it.
            var surface = new SviVolatilitySurface(new ConstantForwardCurve(100), new[] { 1.0 }, new[] { Vogt });
            var local = new LocalVolatilitySurface(surface);
            int floored = 0, regular = 0;
            foreach (double k in ArbitrageChecks.Grid(-1.5, 2.0, 141))
            {
                var e = local.Evaluate(1.0, k);
                Assert.True(double.IsFinite(e.LocalVariance), $"k={k}");
                Assert.InRange(e.LocalVariance, local.MinimumLocalVariance, local.MaximumLocalVariance);
                double g = ArbitrageChecks.ButterflyDensity(Vogt, k);
                Assert.Equal(g, e.Denominator, 14);
                if (g < local.DenominatorFloor)
                {
                    floored++;
                    Assert.True((e.Flags & LocalVarianceFlags.DenominatorFloored) != 0, $"k={k} g={g}");
                    Assert.False(local.TryLocalVariance(1.0, k, out double v));
                    Assert.Equal(e.LocalVariance, v);
                }
                else
                {
                    regular++;
                    Assert.True((e.Flags & LocalVarianceFlags.DenominatorFloored) == 0);
                    Assert.True(e.IsRegular || e.Flags == LocalVarianceFlags.AboveMaximum || e.Flags == LocalVarianceFlags.BelowMinimum);
                    Close(e.Numerator / g, e.IsRegular ? e.LocalVariance : e.Numerator / g, 1e-14, 0, "raw formula");
                }
            }
            Assert.True(floored > 0, "the Vogt slice must trigger the floor");
            Assert.True(regular > 0);
        }

        [Fact]
        public void CalendarArbitrageIsFlooredAndFlagged()
        {
            // Decreasing ATM total variance between T = 1 and T = 2 (accepted as market data): dw/dt < 0 there.
            var surface = new SsviVolatilitySurface(new CarryForward(), Parameters, new[] { 1.0, 2.0, 3.0 }, new[] { 0.10, 0.05, 0.15 });
            Assert.False(surface.IsAtTheMoneyVarianceNonDecreasing);
            var local = new LocalVolatilitySurface(surface);
            var e = local.Evaluate(1.5, 0.1);
            Assert.True(e.Numerator < 0.0);
            Assert.Equal(LocalVarianceFlags.NegativeTimeDerivative | LocalVarianceFlags.BelowMinimum, e.Flags);
            Assert.Equal(local.MinimumLocalVariance, e.LocalVariance);
            Assert.False(local.TryLocalVariance(1.5, 0.1, out double variance));
            Assert.Equal(local.MinimumLocalVariance, variance);
            Assert.Equal(Math.Sqrt(local.MinimumLocalVariance), local.LocalVolatility(1.5, new CarryForward().Forward(1.5)), 12);

            // The increasing segment of the same surface is regular.
            Assert.True(local.TryLocalVariance(2.5, 0.1, out double ok));
            Assert.True(ok > local.MinimumLocalVariance);
        }

        [Fact]
        public void ClampsAndUndefinedPointsAreFiniteAndObservable()
        {
            var surface = Ssvi();
            // A maximum below the actual value flags AboveMaximum and returns exactly the cap.
            var capped = new LocalVolatilitySurface(surface, maximumLocalVariance: 0.01);
            var e = capped.Evaluate(1.5, 0.0);
            Assert.Equal(LocalVarianceFlags.AboveMaximum, e.Flags);
            Assert.Equal(0.01, e.LocalVariance);

            // A denominator floor above g(k) is applied and flagged, and the value is numerator / floor.
            var floorHigh = new LocalVolatilitySurface(surface, denominatorFloor: 10.0);
            var f = floorHigh.Evaluate(1.5, 0.0);
            Assert.True((f.Flags & LocalVarianceFlags.DenominatorFloored) != 0);
            Close(f.Numerator / 10.0, f.LocalVariance, 1e-14, 0, "numerator / floor");

            // Non-positive total variance: undefined, finite fallback.
            var bad = new LocalVolatilitySurface(new TermStructureSurface(new CarryForward(), t => -0.04 * t));
            var u = bad.Evaluate(1.0, 0.0);
            Assert.Equal(LocalVarianceFlags.Undefined, u.Flags);
            Assert.Equal(bad.MinimumLocalVariance, u.LocalVariance);
            Assert.False(bad.TryLocalVariance(1.0, 0.0, out double v));
            Assert.False(double.IsNaN(v));

            Assert.Throws<ArgumentNullException>(() => new LocalVolatilitySurface(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LocalVolatilitySurface(surface, denominatorFloor: 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LocalVolatilitySurface(surface, minimumLocalVariance: 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LocalVolatilitySurface(surface, minimumLocalVariance: 1.0, maximumLocalVariance: 1.0));
        }

        [Fact]
        public void LocalVolatilityOnSviSurfaceMatchesTheCallPriceForm()
        {
            // Same independent check as for SSVI, on the piecewise-linear SVI surface (analytic dw/dt), inside one
            // segment (T in (1, 2), stencil +-0.02), with the same steps and tolerance, constant forward.
            var surface = new SviVolatilitySurface(new ConstantForwardCurve(100), new[] { 0.25, 1.0, 2.0 }, new[]
            {
                new SviRawParameters(0.005, 0.05, -0.5, 0.02, 0.15),
                new SviRawParameters(0.025, 0.09, -0.45, 0.05, 0.25),
                new SviRawParameters(0.055, 0.11, -0.4, 0.08, 0.3),
            });
            var local = new LocalVolatilitySurface(surface);
            foreach (double t in new[] { 1.2, 1.5, 1.8 })
                foreach (double strike in new[] { 80.0, 100.0, 120.0 })
                {
                    Func<double, double, double> call = (T, K) => surface.Price(OptionType.Call, T, K, 1.0);
                    double ct = First(T => call(T, strike), t, 0.01);
                    double ckk = Second(K => call(t, K), strike, 0.5);
                    double reference = ct / (0.5 * strike * strike * ckk); // r = q = 0
                    var e = local.EvaluateAtLevel(t, strike);
                    Assert.True(e.IsRegular, $"({t}, {strike}) {e.Flags}");
                    Close(reference, e.LocalVariance, 1e-5, 0, $"SVI ({t}, {strike})");
                }
        }

        [Fact]
        public void LocalVolatilityAgreesWithQuantLibBicubicLocalVolSurface()
        {
            // QuantLib 1.44: ql.BlackVarianceSurface(ref 2026-12-08, NullCalendar, dates, strikes, vols, Actual365Fixed,
            // Constant extrapolation both sides, interpolator "bicubic") wrapped in ql.LocalVolSurface with flat
            // r = 3% and q = 1.5% (Actual365Fixed) and spot 100. The implied vols are this SSVI surface (linear theta)
            // on a dense grid: expiries every 5 days up to 1400 days plus the pillars (182, 365, 730, 1095 days), strikes
            // 40..300 step 1. Values below are lv.localVol(t, K) at the listed points (script: ql_lv.py, 10 digits).
            // QuantLib differentiates its own interpolated variance surface (dK = 1e-4 K, dt = 1/365), so the agreement
            // measures the formula plus QuantLib's interpolation error: the observed difference is <= 5.2e-6 relative
            // (QuantLib bilinear, its default, is off by 85-97% because a piecewise-linear second derivative in K is
            // meaningless, so that interpolation is not a usable reference). Tolerance 2e-5 = 4x the observed maximum.
            var local = new LocalVolatilitySurface(Ssvi());
            var cases = new (double T, double K, double QuantLib)[]
            {
                (0.75, 100, 0.2193523355), (0.75, 85, 0.2752259032), (0.75, 120, 0.1931357112),
                (1.5, 100, 0.2309598255), (1.5, 80, 0.2881968555), (1.5, 125, 0.2022244652),
                (2.5, 100, 0.2614296023), (2.5, 90, 0.2825471776), (2.5, 115, 0.2396840684),
            };
            foreach (var (t, strike, quantLib) in cases)
                Close(quantLib, local.LocalVolatility(t, strike), 2e-5, 0, $"sigma_loc({t}, {strike})");
        }
    }
}
