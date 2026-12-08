using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    /// <summary>
    /// Hull-White on two curves: the short rate on the discount (OIS) curve, the index (Euribor) on a forecast curve linked to it
    /// by a deterministic basis (<see cref="HullWhiteKernels"/> derives the formulas). Three independent references:
    /// <list type="number">
    /// <item><description>the single-curve prices, to which the dual-curve ones must reduce exactly when the forecast curve is the discount curve;</description></item>
    /// <item><description>model-free parities and the deterministic limit sigma = 0;</description></item>
    /// <item><description>a numerical integration of the payoff of the instrument written from its definition (the Euribor coupon
    /// <c>tau L = rho / P(S, E; x) - 1</c> paid at <c>E</c>) over the Gaussian state at expiry under the expiry-forward measure,
    /// which shares neither the bond-option algebra nor Jamshidian's decomposition with the code;</description></item>
    /// </list>
    /// and QuantLib 1.44 (<c>SwaptionHelper</c> / <c>CapHelper</c> market values with a forecasting index on a distinct discount
    /// curve; <c>JamshidianSwaptionEngine</c> and <c>AnalyticCapFloorEngine</c> model values, which ignore the basis: see
    /// <see cref="QuantLibModelEnginesIgnoreTheBasis"/>).
    /// </summary>
    public class HullWhiteDualCurveTests
    {
        static readonly DateTime Today = new DateTime(2026, 1, 15);
        readonly ITestOutputHelper _output;

        public HullWhiteDualCurveTests(ITestOutputHelper output) { _output = output; }

        // ------------------------------------------------------------------------------------------------ curves

        /// <summary>
        /// Discount factors at year nodes interpolated log-linearly (flat forwards), exactly QuantLib's <c>DiscountCurve</c> default,
        /// on Actual/365 (Fixed) with nodes at whole numbers of days over 365.
        /// </summary>
        sealed class NodeCurve
        {
            readonly double[] _times, _logDf;

            public NodeCurve(double[] times, double[] zeroRates)
            {
                _times = times;
                _logDf = new double[times.Length];
                for (int i = 0; i < times.Length; i++) _logDf[i] = -zeroRates[i] * times[i];
            }

            int Segment(double t)
            {
                int i = 1;
                while (i < _times.Length - 1 && t > _times[i]) i++;
                return i;
            }

            public double Discount(double t)
            {
                int i = Segment(t);
                double w = (t - _times[i - 1]) / (_times[i] - _times[i - 1]);
                return Math.Exp(_logDf[i - 1] + w * (_logDf[i] - _logDf[i - 1]));
            }

            public double Forward(double t)
            {
                int i = Segment(t);
                return -(_logDf[i] - _logDf[i - 1]) / (_times[i] - _times[i - 1]);
            }
        }

        // The curves of tools/QuantLibParity/parity/areas/hwdual.py and of the QuantLib values below (not market data): a
        // continuously compounded zero curve for the discount curve and the same plus a basis of 30-36 bp for the forecast curve.
        static readonly double[] Nodes = { 0, 1, 2, 3, 5, 7, 10, 15, 20, 31 };
        static readonly double[] DiscountZeros = { 0.0190, 0.0190, 0.0198, 0.0210, 0.0228, 0.0245, 0.0262, 0.0280, 0.0288, 0.0290 };
        static readonly double[] BasisSpread = { 0.0030, 0.0030, 0.0031, 0.0032, 0.0034, 0.0035, 0.0036, 0.0036, 0.0035, 0.0034 };

        static readonly NodeCurve Ois = new NodeCurve(Nodes, DiscountZeros);
        static readonly NodeCurve Euribor = new NodeCurve(Nodes, Add(DiscountZeros, BasisSpread));

        static double[] Add(double[] x, double[] y)
        {
            var r = new double[x.Length];
            for (int i = 0; i < r.Length; i++) r[i] = x[i] + y[i];
            return r;
        }

        static HullWhite Single(double a = 0.05, double sigma = 0.009) => new HullWhite(a, sigma, Ois.Discount, Ois.Forward);
        static HullWhite Dual(double a = 0.05, double sigma = 0.009) => Single(a, sigma).WithForecastCurve(Euribor.Discount);

        // A smooth pair for the model-only tests: f(0, t) = 3.5% - 1.5% e^{-0.6 t} and a forecast curve above it by a basis
        // s(t) = 0.30% t + 0.10% (t - (1 - e^{-0.3 t}) / 0.3).
        static double SmoothForward(double t) => 0.035 - 0.015 * Math.Exp(-0.6 * t);
        static double SmoothDiscount(double t) => Math.Exp(-(0.035 * t - 0.015 * (1.0 - Math.Exp(-0.6 * t)) / 0.6));
        static double SmoothForecast(double t, double scale) => SmoothDiscount(t)
            * Math.Exp(-scale * (0.003 * t + 0.001 * (t - (1.0 - Math.Exp(-0.3 * t)) / 0.3)));
        static HullWhite Smooth(double scale, double a = 0.07, double sigma = 0.012) =>
            new HullWhite(a, sigma, SmoothDiscount, SmoothForward).WithForecastCurve(t => SmoothForecast(t, scale));

        // ------------------------------------------------------------------------------------------------ schedules

        static double Years(DateTime date) => (date - Today).TotalDays / 365.0;

        /// <summary>A swap exercised in <paramref name="expiryYears"/> years: annual fixed leg, 6M floating leg, all dates calendar dates (Act/365).</summary>
        static (double Expiry, double[] FixedTimes, double[] FixedAccruals, double[] FloatStarts, double[] FloatEnds) Swap(int expiryYears, int tenorYears, int lagDays = 0)
        {
            DateTime exercise = Today.AddYears(expiryYears);
            DateTime start = exercise.AddDays(lagDays);
            var pay = new double[tenorYears];
            var acc = new double[tenorYears];
            DateTime previous = start;
            for (int k = 1; k <= tenorYears; k++)
            {
                DateTime date = start.AddYears(k);
                pay[k - 1] = Years(date);
                acc[k - 1] = (date - previous).TotalDays / 365.0;
                previous = date;
            }

            int n = 2 * tenorYears;
            var starts = new double[n];
            var ends = new double[n];
            for (int i = 0; i < n; i++)
            {
                starts[i] = Years(start.AddMonths(6 * i));
                ends[i] = Years(start.AddMonths(6 * (i + 1)));
            }

            return (Years(exercise), pay, acc, starts, ends);
        }

        static (double[] Starts, double[] Ends, double[] Accruals) CapLegs(int lengthYears)
        {
            int count = 2 * lengthYears - 1;
            var starts = new double[count];
            var ends = new double[count];
            var accruals = new double[count];
            for (int i = 0; i < count; i++)
            {
                DateTime s = Today.AddMonths(6 * (i + 1)), e = Today.AddMonths(6 * (i + 2));
                starts[i] = Years(s);
                ends[i] = Years(e);
                accruals[i] = (e - s).TotalDays / 365.0;
            }

            return (starts, ends, accruals);
        }

        static void Close(double expected, double actual, double relative, string what)
        {
            Assert.True(Math.Abs(expected - actual) <= relative * Math.Abs(expected),
                $"{what}: expected {expected:R}, got {actual:R}, relative {(actual - expected) / expected:E2}");
        }

        // ------------------------------------------------------------------------------------------------ quadrature (as in HullWhiteTests)

        /// <summary><c>P(0, T) E^T[g(x(T))]</c> by Simpson's rule (x(T) ~ N(-sigma^2 B(T)^2 / 2, V_x(T)); +/- 12 standard deviations).</summary>
        static double ForwardMeasureExpectation(HullWhite model, double expiry, Func<double, double> payoff, double lo = -12.0, double hi = 12.0)
        {
            double b = HullWhiteKernels.B(model.MeanReversion, expiry);
            double mean = -0.5 * model.Volatility * model.Volatility * b * b;
            double sd = Math.Sqrt(model.StateVariance(expiry));
            const int n = 20000;
            double h = (hi - lo) / n, sum = 0.0;
            for (int i = 0; i <= n; i++)
            {
                double z = lo + i * h;
                double w = i == 0 || i == n ? 1.0 : (i % 2 == 1 ? 4.0 : 2.0);
                sum += w * payoff(mean + sd * z) * Math.Exp(-0.5 * z * z);
            }

            return model.DiscountFactor(expiry) * sum * h / 3.0 / Math.Sqrt(2.0 * Math.PI);
        }

        /// <summary><c>P(0, T) E^T[max(g(x(T)), 0)]</c> for a monotone <c>g</c>: the kink is bisected and only the side where g &gt; 0 integrated.</summary>
        static double ForwardMeasureOption(HullWhite model, double expiry, Func<double, double> g)
        {
            double b = HullWhiteKernels.B(model.MeanReversion, expiry);
            double mean = -0.5 * model.Volatility * model.Volatility * b * b;
            double sd = Math.Sqrt(model.StateVariance(expiry));
            Func<double, double> gz = z => g(mean + sd * z);
            double lo = -12.0, hi = 12.0;
            bool positiveLow = gz(lo) > 0.0;
            if (positiveLow == gz(hi) > 0.0)
                return positiveLow ? ForwardMeasureExpectation(model, expiry, g) : 0.0;
            for (int i = 0; i < 200; i++)
            {
                double mid = 0.5 * (lo + hi);
                if (gz(mid) > 0.0 == positiveLow) lo = mid; else hi = mid;
            }

            double root = 0.5 * (lo + hi);
            Func<double, double> payoff = x => Math.Max(g(x), 0.0);
            return positiveLow
                ? ForwardMeasureExpectation(model, expiry, payoff, -12.0, root)
                : ForwardMeasureExpectation(model, expiry, payoff, root, 12.0);
        }

        /// <summary>
        /// The value at expiry, given the state, of the swap paying the fixed rate against the Euribor coupons, from the definition:
        /// each coupon <c>tau L_i = rho_i / P(S_i, E_i; x) - 1</c> fixed at its start and paid at its end is brought back to the expiry
        /// by <c>P(T_e, S_i) E[...]</c>, i.e. its value at <c>T_e</c> is <c>rho_i P(T_e, S_i) - P(T_e, E_i)</c> (the identity
        /// <c>E[D(S, E) (rho / P(S, E) - 1)] = rho P(T_e, S) - P(T_e, E)</c> is exact for any fixing before the start).
        /// </summary>
        static double SwapValue(HullWhite model, double expiry, double[] fixedTimes, double[] fixedAccruals, double rate, double[] starts, double[] ends, double x)
        {
            double value = 0.0;
            for (int i = 0; i < starts.Length; i++)
            {
                double rho = model.ForecastDiscountFactor(starts[i]) / model.ForecastDiscountFactor(ends[i])
                    * (model.DiscountFactor(ends[i]) / model.DiscountFactor(starts[i]));
                value += rho * model.ZeroCouponBond(expiry, starts[i], x) - model.ZeroCouponBond(expiry, ends[i], x);
            }

            for (int k = 0; k < fixedTimes.Length; k++)
                value -= rate * fixedAccruals[k] * model.ZeroCouponBond(expiry, fixedTimes[k], x);
            return value;
        }

        // ------------------------------------------------------------------------------------------------ reduction to the single curve

        [Fact]
        public void WithoutAForecastCurveTheIndexPricesAreTheSingleCurveOnes()
        {
            var model = Single();
            Assert.False(model.HasForecastCurve);
            Assert.Equal(1.0, model.BasisRatio(1.0, 1.5), 1e-15);
            Assert.Equal(model.DiscountFactor(2.0), model.ForecastDiscountFactor(2.0));
            foreach (var (ey, ty, strike) in new[] { (1, 5, 0.025), (5, 10, 0.04), (2, 3, 0.01), (10, 10, 0.03) })
            {
                var (expiry, pay, acc, starts, ends) = Swap(ey, ty);
                Close(model.ForwardSwapRate(expiry, pay, acc), model.IndexForwardSwapRate(pay, acc, starts, ends), 1e-13, "forward swap rate");
                foreach (var type in new[] { SwaptionType.Payer, SwaptionType.Receiver })
                    Close(model.Swaption(type, expiry, pay, acc, strike), model.IndexSwaption(type, expiry, pay, acc, strike, starts, ends), 1e-12,
                        $"{ey}Yx{ty}Y {type}");
            }

            var (cs, ce, ca) = CapLegs(5);
            Close(model.Cap(cs, ce, ca, 0.03), model.IndexCap(cs, ce, ca, 0.03), 1e-13, "cap");
            Close(model.Floor(cs, ce, ca, 0.03), model.IndexFloor(cs, ce, ca, 0.03), 1e-13, "floor");
            Close(model.Caplet(1.0, 1.5, 0.5, 0.02), model.IndexCaplet(1.0, 1.5, 0.5, 0.02), 1e-12, "caplet");
            Close(model.Floorlet(1.0, 1.5, 0.5, 0.02, 7.0), model.IndexFloorlet(1.0, 1.5, 0.5, 0.02, 7.0), 1e-12, "floorlet");
        }

        [Fact]
        public void ForecastCurveEqualToTheDiscountCurveReducesToTheSingleCurvePrices()
        {
            var model = Single().WithForecastCurve(Ois.Discount);
            Assert.True(model.HasForecastCurve);
            var (expiry, pay, acc, starts, ends) = Swap(3, 7);
            Close(1.0, model.BasisRatio(starts[2], ends[2]), 1e-15, "rho");
            Close(Single().Swaption(SwaptionType.Payer, expiry, pay, acc, 0.03), model.IndexSwaption(SwaptionType.Payer, expiry, pay, acc, 0.03, starts, ends), 1e-12, "swaption");
            var (cs, ce, ca) = CapLegs(7);
            Close(Single().Cap(cs, ce, ca, 0.03), model.IndexCap(cs, ce, ca, 0.03), 1e-13, "cap");
        }

        [Fact]
        public void WithParametersKeepsTheForecastCurve()
        {
            var model = Dual().WithParameters(0.1, 0.02);
            Assert.True(model.HasForecastCurve);
            Assert.Equal(Euribor.Discount(3.0), model.ForecastDiscountFactor(3.0));
            Assert.Equal(0.1, model.MeanReversion);
            Assert.Equal(0.02, model.Volatility);
            Assert.False(Dual().WithParameters(0.1, 0.02).Equals(Single()));
        }

        // ------------------------------------------------------------------------------------------------ parities and limits

        [Fact]
        public void PayerMinusReceiverIsTheForwardSwapValueAndTheForwardSwapRateIsTheDualCurveOne()
        {
            var model = Smooth(1.0);
            foreach (var (ey, ty, lag) in new[] { (1, 5, 0), (5, 10, 0), (2, 3, 2) })
            {
                var (expiry, pay, acc, starts, ends) = Swap(ey, ty, lag);
                double annuity = 0.0;
                for (int k = 0; k < pay.Length; k++) annuity += acc[k] * model.DiscountFactor(pay[k]);
                double floating = 0.0;
                for (int i = 0; i < starts.Length; i++)
                    floating += (model.ForecastDiscountFactor(starts[i]) / model.ForecastDiscountFactor(ends[i]) - 1.0) * model.DiscountFactor(ends[i]);
                double forward = model.IndexForwardSwapRate(pay, acc, starts, ends);
                Close(floating / annuity, forward, 1e-14, "forward swap rate");
                foreach (double strike in new[] { 0.01, forward, 0.06 })
                {
                    double payer = model.IndexSwaption(SwaptionType.Payer, expiry, pay, acc, strike, starts, ends);
                    double receiver = model.IndexSwaption(SwaptionType.Receiver, expiry, pay, acc, strike, starts, ends);
                    double difference = annuity * (forward - strike);
                    Assert.True(Math.Abs(difference - (payer - receiver)) < 1e-12 + 1e-9 * Math.Abs(difference),
                        $"{ey}Yx{ty}Y lag {lag} K {strike:P2}: payer - receiver {payer - receiver:R}, expected {difference:R}");
                }
            }
        }

        [Fact]
        public void CapMinusFloorIsTheSumOfDiscountedForwardDifferences()
        {
            var model = Smooth(1.0);
            var (starts, ends, accruals) = CapLegs(6);
            double strike = 0.034, expected = 0.0;
            for (int i = 0; i < starts.Length; i++)
                expected += accruals[i] * model.DiscountFactor(ends[i]) * (model.ForecastRate(starts[i], ends[i], accruals[i]) - strike);
            Close(expected, model.IndexCap(starts, ends, accruals, strike) - model.IndexFloor(starts, ends, accruals, strike), 1e-11, "cap - floor");
            double caplets = 0.0;
            for (int i = 0; i < starts.Length; i++) caplets += model.IndexCaplet(starts[i], ends[i], accruals[i], strike);
            Close(caplets, model.IndexCap(starts, ends, accruals, strike), 1e-14, "cap = sum of caplets");
        }

        [Fact]
        public void ZeroVolatilityIsTheIntrinsicValueOnTheForwardCurves()
        {
            var model = Smooth(1.0, sigma: 0.0);
            var (expiry, pay, acc, starts, ends) = Swap(2, 5);
            double annuity = 0.0;
            for (int k = 0; k < pay.Length; k++) annuity += acc[k] * model.DiscountFactor(pay[k]);
            double forward = model.IndexForwardSwapRate(pay, acc, starts, ends);
            Close(annuity * Math.Max(forward - 0.02, 0.0), model.IndexSwaption(SwaptionType.Payer, expiry, pay, acc, 0.02, starts, ends), 1e-12, "payer");
            Close(annuity * Math.Max(0.05 - forward, 0.0), model.IndexSwaption(SwaptionType.Receiver, expiry, pay, acc, 0.05, starts, ends), 1e-12, "receiver");
            double expected = 0.5 * model.DiscountFactor(2.5) * Math.Max(model.ForecastRate(2.0, 2.5, 0.5) - 0.03, 0.0);
            Close(expected, model.IndexCaplet(2.0, 2.5, 0.5, 0.03), 1e-12, "caplet");
        }

        [Fact]
        public void APositiveBasisRaisesPayerSwaptionsAndCapsAndANegativeBasisLowersThemAtAFixedStrike()
        {
            var (expiry, pay, acc, starts, ends) = Swap(2, 5);
            var (cs, ce, ca) = CapLegs(5);
            double single = Smooth(0.0).IndexSwaption(SwaptionType.Payer, expiry, pay, acc, 0.035, starts, ends);
            double singleCap = Smooth(0.0).IndexCap(cs, ce, ca, 0.035);
            Assert.True(Smooth(1.0).IndexSwaption(SwaptionType.Payer, expiry, pay, acc, 0.035, starts, ends) > single);
            Assert.True(Smooth(-1.0).IndexSwaption(SwaptionType.Payer, expiry, pay, acc, 0.035, starts, ends) < single);
            Assert.True(Smooth(1.0).IndexCap(cs, ce, ca, 0.035) > singleCap);
            Assert.True(Smooth(-1.0).IndexCap(cs, ce, ca, 0.035) < singleCap);
        }

        // ------------------------------------------------------------------------------------------------ numerical integration

        [Fact]
        public void SwaptionsMatchTheNumericalIntegrationOfTheirPayoffUnderTheGaussianState()
        {
            // Payoff max(+-V(x), 0) of the swap value from its definition, integrated over x(T_e) ~ N(-sigma^2 B^2 / 2, V_x) (the
            // expiry-forward measure): 24 cases (positive and negative basis, payer and receiver, spot lag, three strikes).
            double worst = 0.0;
            foreach (double scale in new[] { 1.0, -1.0 })
            {
                var model = Smooth(scale);
                foreach (var (ey, ty, lag) in new[] { (1, 5, 0), (5, 10, 0), (3, 4, 2), (0, 2, 0) })
                {
                    var (expiry, pay, acc, starts, ends) = Swap(ey, ty, lag);
                    double forward = model.IndexForwardSwapRate(pay, acc, starts, ends);
                    foreach (double strike in new[] { forward - 0.01, forward, forward + 0.01 })
                    {
                        foreach (var type in new[] { SwaptionType.Payer, SwaptionType.Receiver })
                        {
                            int sign = (int)type;
                            double expected = expiry == 0.0
                                ? model.DiscountFactor(0.0) * Math.Max(sign * SwapValue(model, 0.0, pay, acc, strike, starts, ends, 0.0), 0.0)
                                : ForwardMeasureOption(model, expiry, x => sign * SwapValue(model, expiry, pay, acc, strike, starts, ends, x));
                            double actual = model.IndexSwaption(type, expiry, pay, acc, strike, starts, ends);
                            double error = Math.Abs(actual - expected) / Math.Max(Math.Abs(expected), 1e-4);
                            worst = Math.Max(worst, error);
                            Assert.True(error < 1e-10, $"basis {scale}, {ey}Yx{ty}Y lag {lag}, {type}, K {strike:P3}: closed form {actual:R}, integration {expected:R}");
                        }
                    }
                }
            }

            _output.WriteLine($"swaptions vs numerical integration: worst error {worst:E2} (relative, price floor 1e-4)");
        }

        [Fact]
        public void CapletsAndFloorletsMatchTheNumericalIntegrationOfTheEuriborCouponPayoff()
        {
            // Coupon tau (L - K)^+ paid at E with 1 + tau L = rho / P(S, E; x), brought back to S by P(S, E; x):
            // P (rho / P - 1 - tau K)^+ , integrated over the state at S.
            double worst = 0.0;
            foreach (double scale in new[] { 1.0, -1.0 })
            {
                var model = Smooth(scale);
                foreach (var (start, end) in new[] { (0.5, 1.0), (2.0, 2.5), (7.0, 7.5) })
                {
                    double tau = end - start;
                    double rho = model.BasisRatio(start, end);
                    double forecast = model.ForecastRate(start, end, tau);
                    foreach (double strike in new[] { forecast - 0.01, forecast, forecast + 0.01 })
                    {
                        double caplet = ForwardMeasureOption(model, start,
                            x => { double p = model.ZeroCouponBond(start, end, x); return p * (rho / p - 1.0 - tau * strike); }) * tau / tau;
                        double floorlet = ForwardMeasureOption(model, start,
                            x => { double p = model.ZeroCouponBond(start, end, x); return -p * (rho / p - 1.0 - tau * strike); });
                        double capletError = Math.Abs(model.IndexCaplet(start, end, tau, strike) - caplet) / Math.Max(caplet, 1e-4);
                        double floorletError = Math.Abs(model.IndexFloorlet(start, end, tau, strike) - floorlet) / Math.Max(floorlet, 1e-4);
                        worst = Math.Max(worst, Math.Max(capletError, floorletError));
                        Assert.True(capletError < 1e-10, $"basis {scale} caplet [{start}, {end}] K {strike:P3}: {model.IndexCaplet(start, end, tau, strike):R} vs {caplet:R}");
                        Assert.True(floorletError < 1e-10, $"basis {scale} floorlet [{start}, {end}] K {strike:P3}: {model.IndexFloorlet(start, end, tau, strike):R} vs {floorlet:R}");
                    }
                }
            }

            _output.WriteLine($"caplets / floorlets vs numerical integration: worst error {worst:E2} (relative, price floor 1e-4)");
        }

        [Fact]
        public void ExpectedValueOfTheFloatingLegIsTheDualCurveFloatingLeg()
        {
            // E[exp(-int r) (rho / P(S, E; x) - 1) paid at E] = rho P(0, S) - P(0, E) = (F(S) / F(E) - 1) D(E): the model reprices today's
            // Euribor forwards by construction (the integration is of the payoff over the state at S, with the probability measure of S).
            var model = Smooth(1.0);
            foreach (var (start, end) in new[] { (0.5, 1.0), (4.0, 4.5) })
            {
                double rho = model.BasisRatio(start, end);
                double integrated = ForwardMeasureExpectation(model, start, x => rho - model.ZeroCouponBond(start, end, x));
                Close((model.ForecastDiscountFactor(start) / model.ForecastDiscountFactor(end) - 1.0) * model.DiscountFactor(end), integrated, 1e-11, "floating coupon");
            }
        }

        // ------------------------------------------------------------------------------------------------ validation

        [Fact]
        public void ArgumentsAreValidated()
        {
            var model = Dual();
            var (expiry, pay, acc, starts, ends) = Swap(2, 3);
            Assert.Throws<ArgumentNullException>(() => Single().WithForecastCurve(null));
            Assert.Throws<ArgumentException>(() => model.IndexSwaption(SwaptionType.Payer, expiry, pay, new[] { 1.0 }, 0.03, starts, ends));
            Assert.Throws<ArgumentException>(() => model.IndexSwaption(SwaptionType.Payer, expiry, pay, acc, 0.03, starts, new[] { 1.0 }));
            Assert.Throws<ArgumentException>(() => model.IndexSwaption(SwaptionType.Payer, expiry + 0.5, pay, acc, 0.03, starts, ends));
            Assert.Throws<ArgumentException>(() => model.IndexSwaption(SwaptionType.Payer, expiry, pay, new[] { 1.0, 0.0, 1.0 }, 0.03, starts, ends));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.IndexSwaption((SwaptionType)0, expiry, pay, acc, 0.03, starts, ends));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.IndexSwaption(SwaptionType.Payer, expiry, pay, acc, -0.03, starts, ends));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.IndexCaplet(1.0, 1.5, 0.5, -3.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.IndexCaplet(1.0, 1.0, 0.5, 0.03));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.IndexCaplet(1.0, 1.5, 0.0, 0.03));
            Assert.Throws<ArgumentException>(() => model.IndexCap(new[] { 1.0 }, new[] { 1.5, 2.0 }, new[] { 0.5 }, 0.03));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.ForecastDiscountFactor(-1.0));
            Assert.Throws<InvalidOperationException>(() => Single().WithForecastCurve(t => -1.0).ForecastDiscountFactor(1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.ForecastRate(1.0, 1.5, 0.0));
            Assert.Throws<ArgumentNullException>(() => HullWhiteCalibrationTarget.IndexSwaption(null, SwaptionType.Payer, expiry, pay, acc, 0.03, starts, ends, VolatilityQuote.Normal(0.01)));
            Assert.Throws<ArgumentNullException>(() => HullWhiteCalibrationTarget.IndexCap(null, starts, ends, acc, 0.03, VolatilityQuote.Normal(0.01)));
        }

        // ------------------------------------------------------------------------------------------------ QuantLib 1.44

        // QuantLib 1.44 (tools/QuantLibParity/parity/areas/hwdual.py): evaluation date 2026-01-15, the two DiscountCurve above
        // (Actual/365 Fixed, log-linear discount factors, nodes at 0, 1, 2, 3, 5, 7, 10, 15, 20, 31 years), HullWhite(discount, a =
        // 0.05, sigma = 0.009), an IborIndex of tenor 6M forecasting on the Euribor curve ("dual") or on the discount curve ("single"),
        // NullCalendar, Unadjusted, Actual/365, no fixing days, and
        //   SwaptionHelper(maturity, length, vol, index, 1Y, Act/365, Act/365, discountCurve, RelativePriceError, strike, 1.0, type, shift)
        //   CapHelper(length, vol, index, Semiannual, Act/365, includeFirstSwaplet = false, discountCurve, RelativePriceError, type, shift)
        // with Normal 85 bp, ShiftedLognormal 35% (2% shift) and 30% lognormal; the swaption strike is the helper's ATM strike (the
        // dual-curve forward swap rate) plus an offset, the cap strike the fair rate of the semi-annual swap.
        // (expiry years, tenor years, strike, marketValue Normal / Shifted / Lognormal, modelValue of the JamshidianSwaptionEngine)

        static readonly (int Expiry, int Tenor, double Strike, double Normal, double Shifted, double Lognormal, double Model)[] DualSwaptions =
        {
            (1, 5, 0.028580715802917853, 0.015520491662718065, 0.030889175272849973, 0.015597490945362152, 0.024288059687585913),
            (2, 5, 0.03539275112125236, 0.012063357519829156, 0.035786104175309565, 0.01504046485023709, 0.006038483304835944),
            (5, 5, 0.023906714894229235, 0.014769697881936423, 0.04243953545672389, 0.01453670171708193, 0.015864062562906227),
            (1, 10, 0.03131198414153675, 0.028988051670234802, 0.06093611521389486, 0.031915803385669975, 0.04351485100406114),
            (5, 10, 0.044777371305439524, 0.02742705640125449, 0.10329568546723307, 0.04674139964432808, 0.010618748547235901),
            (10, 10, 0.03541206686518543, 0.06973155205364266, 0.15133944665489218, 0.08399061490647336, 0.060606537279102174),
        };

        // (cap length years, marketValue Normal / Shifted / Lognormal, modelValue of the AnalyticCapFloorEngine)
        static readonly (int Length, double Normal, double Shifted, double Lognormal, double Model)[] DualCaps =
        {
            (2, 0.004855469212144082, 0.008592963123712643, 0.004008361759856034, 0.0030617136826017115),
            (5, 0.022194442829677998, 0.04156710688437676, 0.021138437113558832, 0.01566133308042609),
            (10, 0.061140072143623124, 0.12078072713881322, 0.0649195810848759, 0.043691537483872674),
        };

        // Same helpers with the index forecasting on the discount curve (one curve).
        static readonly (int Expiry, int Tenor, double Strike, double Normal, double Shifted, double Lognormal, double Model)[] SingleSwaptions =
        {
            (1, 5, 0.02496788929329686, 0.015520491662718247, 0.028592024449902012, 0.013625845827739855, 0.014519105654723984),
            (2, 5, 0.03165998168589748, 0.012063357519829126, 0.03259371848867474, 0.012436750664125673, 0.010467099435790996),
            (5, 5, 0.02001931884581786, 0.014769697881936461, 0.037765502857018296, 0.010944825280305428, 0.010877943166280036),
            (1, 10, 0.027583582599858728, 0.028988051670234712, 0.05650841065893802, 0.028115503474647266, 0.02424995805899089),
            (5, 10, 0.04098151732216944, 0.027427056401254594, 0.09471650662013976, 0.03971607894217035, 0.01659172963541146),
            (10, 10, 0.03191214222506364, 0.06973155205364281, 0.14178057819292836, 0.07568946649372299, 0.048233267784514755),
        };

        static readonly (int Length, double Normal, double Shifted, double Lognormal, double Model)[] SingleCaps =
        {
            (2, 0.0048487759410647405, 0.007962923389147685, 0.0034664094749730324, 0.004984775359848464),
            (5, 0.022077728663693123, 0.03845208165671604, 0.01845065692670126, 0.021806721951972623),
            (10, 0.060848933061245794, 0.11197134135141174, 0.057337684070511, 0.056637204056082996),
        };

        static readonly VolatilityQuote[] Quotes =
        {
            VolatilityQuote.Normal(0.0085), VolatilityQuote.ShiftedLognormal(0.35, 0.02), VolatilityQuote.Lognormal(0.30),
        };

        static SwaptionType OutOfTheMoney(double forward, double strike) => strike >= forward ? SwaptionType.Payer : SwaptionType.Receiver;

        // QuantLib's SwaptionHelper: a receiver when strike <= forward, a payer above. At the money (offset 0, strike equal to the forward to
        // the last digit) the market price is the same for both but a model that ignores the basis prices them differently: QuantLib's choice
        // of the receiver matters for the model value.
        static SwaptionType QuantLibType(double forward, double strike) => strike <= forward * (1.0 + 1e-12) ? SwaptionType.Receiver : SwaptionType.Payer;

        static void CheckSwaptionMarketPrices(HullWhite curve, (int Expiry, int Tenor, double Strike, double Normal, double Shifted, double Lognormal, double Model)[] cases, string label)
        {
            foreach (var s in cases)
            {
                var (expiry, pay, acc, starts, ends) = Swap(s.Expiry, s.Tenor);
                double forward = curve.IndexForwardSwapRate(pay, acc, starts, ends);
                double[] expected = { s.Normal, s.Shifted, s.Lognormal };
                for (int q = 0; q < Quotes.Length; q++)
                {
                    var target = HullWhiteCalibrationTarget.IndexSwaption(curve, OutOfTheMoney(forward, s.Strike), expiry, pay, acc, s.Strike, starts, ends, Quotes[q]);
                    Close(expected[q], target.MarketPrice, 1e-12, $"{label} {s.Expiry}Yx{s.Tenor}Y K={s.Strike:P3} {Quotes[q].Type}");
                }
            }
        }

        static double CapStrike(HullWhite curve, int length)
        {
            var (starts, ends, accruals) = CapLegs(length);
            return curve.IndexForwardSwapRate(ends, accruals, starts, ends);
        }

        static void CheckCapMarketPrices(HullWhite curve, (int Length, double Normal, double Shifted, double Lognormal, double Model)[] cases, string label)
        {
            foreach (var c in cases)
            {
                var (starts, ends, accruals) = CapLegs(c.Length);
                double strike = CapStrike(curve, c.Length);
                double[] expected = { c.Normal, c.Shifted, c.Lognormal };
                for (int q = 0; q < Quotes.Length; q++)
                    Close(expected[q], HullWhiteCalibrationTarget.IndexCap(curve, starts, ends, accruals, strike, Quotes[q]).MarketPrice, 1e-12,
                        $"{label} {c.Length}Y cap {Quotes[q].Type}");
            }
        }

        [Fact]
        public void MarketPricesOfDualCurveTargetsMatchQuantLibHelpers()
        {
            // The market side: annuity of the discount curve times the (Bachelier | shifted Black | Black) price on the dual-curve forward swap
            // rate (swaptions), and the sum over the caplets of the forecast forwards discounted on the discount curve (caps), for the three
            // quote types; QuantLib's BlackSwaptionEngine / BachelierSwaptionEngine / BlackCapFloorEngine / BachelierCapFloorEngine with the
            // discount curve as termStructure and the index's own forecast curve. Both are double-precision sums of a few dozen terms.
            CheckSwaptionMarketPrices(Dual(), DualSwaptions, "dual swaption");
            CheckCapMarketPrices(Dual(), DualCaps, "dual cap");
        }

        [Fact]
        public void MarketPricesWithTheForecastCurveEqualToTheDiscountCurveMatchQuantLibHelpers()
        {
            CheckSwaptionMarketPrices(Single(), SingleSwaptions, "single swaption");
            CheckCapMarketPrices(Single(), SingleCaps, "single cap");
        }

        [Fact]
        public void QuantLibModelEnginesIgnoreTheBasis()
        {
            // QuantLib 1.44 JamshidianSwaptionEngine reads only the fixed leg (the floating leg is "nominal at the start minus nominal at the
            // end" on the model curve) and requires a zero floating spread; AnalyticCapFloorEngine reads the forecast forward only for a caplet
            // already fixed and otherwise prices (1 + tau K) puts on the model's bond of strike 1 / (1 + tau K). So their value for an
            // Euribor swaption or cap on a distinct discount curve is the SINGLE-curve price on the discount curve: HullWhite.Swaption / Cap.
            // The dual-curve price (IndexSwaption / IndexCap) differs, by the amounts printed (the strike is the dual-curve forward).
            var model = Single();
            double worstSwaption = 0.0, worstCap = 0.0, largestGap = 0.0;
            foreach (var s in DualSwaptions)
            {
                var (expiry, pay, acc, starts, ends) = Swap(s.Expiry, s.Tenor);
                var type = QuantLibType(Dual().IndexForwardSwapRate(pay, acc, starts, ends), s.Strike);
                double singleCurve = model.Swaption(type, expiry, pay, acc, s.Strike);
                worstSwaption = Math.Max(worstSwaption, Math.Abs(singleCurve / s.Model - 1.0));
                // Jamshidian's critical rate is found to 1e-8 by QuantLib's Brent (the library solves to 1e-15): the price of the far
                // out-of-the-money 5Yx10Y receiver differs by 1.3e-7 relative, 1e-6 is asserted.
                Close(s.Model, singleCurve, 1e-6, $"{s.Expiry}Yx{s.Tenor}Y: QuantLib Jamshidian vs single-curve Swaption");
                largestGap = Math.Max(largestGap, Math.Abs(Dual().IndexSwaption(type, expiry, pay, acc, s.Strike, starts, ends) / s.Model - 1.0));
            }

            foreach (var c in DualCaps)
            {
                var (starts, ends, accruals) = CapLegs(c.Length);
                double singleCurve = model.Cap(starts, ends, accruals, CapStrike(Dual(), c.Length));
                worstCap = Math.Max(worstCap, Math.Abs(singleCurve / c.Model - 1.0));
                Close(c.Model, singleCurve, 1e-12, $"{c.Length}Y cap: QuantLib AnalyticCapFloorEngine vs single-curve Cap");
                largestGap = Math.Max(largestGap, Math.Abs(Dual().IndexCap(starts, ends, accruals, CapStrike(Dual(), c.Length)) / c.Model - 1.0));
            }

            _output.WriteLine($"QuantLib model engines vs single-curve prices: swaptions {worstSwaption:E2}, caps {worstCap:E2}; dual-curve price differs from QuantLib's engines by up to {largestGap:P1}");
            Assert.True(largestGap > 0.05, "the dual-curve price must differ visibly from the basis-ignoring engines on this basis");
        }

        [Fact]
        public void ModelPricesWithTheForecastCurveEqualToTheDiscountCurveMatchQuantLibEngines()
        {
            var model = Single();
            foreach (var s in SingleSwaptions)
            {
                var (expiry, pay, acc, starts, ends) = Swap(s.Expiry, s.Tenor);
                var type = QuantLibType(model.IndexForwardSwapRate(pay, acc, starts, ends), s.Strike);
                Close(s.Model, model.IndexSwaption(type, expiry, pay, acc, s.Strike, starts, ends), 1e-6, $"{s.Expiry}Yx{s.Tenor}Y swaption (QuantLib's Brent tolerance on r* is 1e-8)");
            }

            foreach (var c in SingleCaps)
            {
                var (starts, ends, accruals) = CapLegs(c.Length);
                Close(c.Model, model.IndexCap(starts, ends, accruals, CapStrike(model, c.Length)), 1e-12, $"{c.Length}Y cap");
            }
        }

        // ------------------------------------------------------------------------------------------------ calibration

        // (expiry years, tenor years, normal vol, ATM strike (the dual-curve forward swap rate), helper market value) on the dual-curve setup.
        static readonly (int Expiry, int Tenor, double Vol, double Strike, double Market)[] DualGrid =
        {
            (1, 5, 0.0095, 0.028580715802917853, 0.017346431858331953),
            (2, 5, 0.0092, 0.030392751121252365, 0.023151633759521055),
            (5, 5, 0.0085, 0.03390671489422924, 0.031028832431064295),
            (10, 5, 0.0075, 0.03579332831834397, 0.033181364353460543),
            (1, 10, 0.009, 0.03131198414153675, 0.0306932311802486),
            (5, 10, 0.007, 0.03477737130543952, 0.04745173934683015),
        };

        static List<HullWhiteCalibrationTarget> GridTargets(HullWhite curve)
        {
            var targets = new List<HullWhiteCalibrationTarget>();
            foreach (var g in DualGrid)
            {
                var (expiry, pay, acc, starts, ends) = Swap(g.Expiry, g.Tenor);
                var target = HullWhiteCalibrationTarget.IndexSwaption(curve, SwaptionType.Payer, expiry, pay, acc, g.Strike, starts, ends, VolatilityQuote.Normal(g.Vol));
                Close(g.Market, target.MarketPrice, 1e-12, $"{g.Expiry}Yx{g.Tenor}Y market price");
                targets.Add(target);
            }

            return targets;
        }

        [Fact]
        public void CalibrationRecoversTheParametersOfADualCurveModel()
        {
            // Normal volatilities implied by the dual-curve model prices of a known (a, sigma) (Bachelier implied vol of the model price on the
            // dual-curve forward and the OIS annuity), then calibrated from another starting point: the parameters come back.
            const double a = 0.06, sigma = 0.0085;
            var truth = Dual(a, sigma);
            var targets = new List<HullWhiteCalibrationTarget>();
            foreach (var g in DualGrid)
            {
                var (expiry, pay, acc, starts, ends) = Swap(g.Expiry, g.Tenor);
                double forward = truth.IndexForwardSwapRate(pay, acc, starts, ends);
                double annuity = 0.0;
                for (int k = 0; k < pay.Length; k++) annuity += acc[k] * truth.DiscountFactor(pay[k]);
                double price = truth.IndexSwaption(SwaptionType.Payer, expiry, pay, acc, g.Strike, starts, ends);
                double vol = ImpliedVolatility.Bachelier(forward, g.Strike, expiry, annuity, price, OptionType.Call);
                targets.Add(HullWhiteCalibrationTarget.IndexSwaption(truth, SwaptionType.Payer, expiry, pay, acc, g.Strike, starts, ends, VolatilityQuote.Normal(vol)));
            }

            var result = HullWhiteCalibrator.Calibrate(Dual(0.02, 0.004), targets);
            _output.WriteLine($"a = {result.Model.MeanReversion:R}, sigma = {result.Model.Volatility:R}, RMS {result.RootMeanSquareRelativeError:E2}");
            Close(a, result.Model.MeanReversion, 1e-6, "mean reversion");
            Close(sigma, result.Model.Volatility, 1e-6, "sigma");
            Assert.True(result.Model.HasForecastCurve);
            Assert.True(result.RootMeanSquareRelativeError < 1e-9, $"rmse {result.RootMeanSquareRelativeError}");
        }

        [Fact]
        public void CalibrationWithTheForecastCurveEqualToTheDiscountCurveMatchesQuantLib()
        {
            // QuantLib 1.44, SwaptionHelpers on the "single" setup (index on the discount curve), HullWhite(0.1, 0.01) calibrated by
            // LevenbergMarquardt(1e-14, 1e-14, 1e-14), EndCriteria(2000, 200, 1e-14, 1e-14, 1e-14), JamshidianSwaptionEngine: the grid is not
            // generated by a Hull-White model (RMS relative price error 3.96%); both optimisers find the minimum of the same least squares.
            const double qlA = 0.07172439223697293, qlSigma = 0.011632566615753336;
            var single = Single(0.03, 0.005);
            var targets = new List<HullWhiteCalibrationTarget>();
            var singleGrid = new (int Expiry, int Tenor, double Vol, double Strike, double Market)[]
            {
                (1, 5, 0.0095, 0.02496788929329686, 0.017346431858332137),
                (2, 5, 0.0092, 0.02665998168589748, 0.02315163375952111),
                (5, 5, 0.0085, 0.03001931884581786, 0.031028832431064267),
                (10, 5, 0.0075, 0.032104293514096244, 0.03318136435346046),
                (1, 10, 0.009, 0.027583582599858728, 0.03069323118024851),
                (5, 10, 0.007, 0.030981517322169437, 0.047451739346830245),
            };
            foreach (var g in singleGrid)
            {
                var (expiry, pay, acc, starts, ends) = Swap(g.Expiry, g.Tenor);
                var target = HullWhiteCalibrationTarget.IndexSwaption(single, SwaptionType.Payer, expiry, pay, acc, g.Strike, starts, ends, VolatilityQuote.Normal(g.Vol));
                Close(g.Market, target.MarketPrice, 1e-12, $"{g.Expiry}Yx{g.Tenor}Y market price");
                targets.Add(target);
            }

            var result = HullWhiteCalibrator.Calibrate(single, targets);
            _output.WriteLine($"a = {result.Model.MeanReversion:R} (QuantLib {qlA:R}), sigma = {result.Model.Volatility:R} (QuantLib {qlSigma:R}), RMS {result.RootMeanSquareRelativeError:R}");
            Close(qlA, result.Model.MeanReversion, 1e-5, "mean reversion");
            Close(qlSigma, result.Model.Volatility, 1e-5, "sigma");
        }
    }
}
