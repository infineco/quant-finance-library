using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    /// <summary>
    /// Volatility quote types (lognormal, shifted lognormal, normal) in <see cref="HullWhiteCalibrationTarget"/>: the market
    /// price of swaption and cap targets against QuantLib 1.44's <c>SwaptionHelper</c> / <c>CapHelper</c> with
    /// <c>ql.Normal</c> / <c>ql.ShiftedLognormal</c> volatility types, and a Hull-White calibration to a normal-volatility
    /// swaption grid against <c>ql.JamshidianSwaptionEngine</c> with <c>ql.LevenbergMarquardt</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Setup of the QuantLib side (single flat curve): evaluation date 2026-01-15, <c>FlatForward</c> with a continuously
    /// compounded rate on Actual/365 (Fixed), an <c>IborIndex</c> of tenor 6M on a <c>NullCalendar</c>, Unadjusted, Actual/365, no
    /// fixing days, so every date is an exact calendar date and every time is a number of days over 365.
    /// <c>SwaptionHelper(maturity, length, vol, index, fixedLegTenor = 1Y, Act/365, Act/365, curve, RelativePriceError, strike, 1.0,
    /// volatilityType, shift)</c>: exercise at <c>today + maturity</c>, annual fixed leg, 6M floating leg;
    /// <c>CapHelper(length, vol, index, Semiannual, Act/365, includeFirstSwaplet = false, curve, RelativePriceError, type,
    /// shift)</c>: caplets from <c>today + 6M</c> to <c>today + length</c> struck at the helper's own strike, the fair rate of
    /// the semi-annual swap over the same dates. The tests rebuild these times and accruals from the calendar dates and pass
    /// them to the target; the fair rates are recomputed from the curve and must equal QuantLib's.
    /// </para>
    /// </remarks>
    public class HullWhiteQuoteTests
    {
        const double Eps = 2.220446049250313e-16;
        static readonly DateTime Today = new DateTime(2026, 1, 15);
        readonly ITestOutputHelper _output;

        public HullWhiteQuoteTests(ITestOutputHelper output) { _output = output; }

        // Quotes used in the QuantLib runs (curve r = 3%): normal 85 bp, shifted lognormal 35% with a 2% shift, lognormal 30%.
        static readonly VolatilityQuote[] Quotes =
        {
            VolatilityQuote.Normal(0.0085), VolatilityQuote.ShiftedLognormal(0.35, 0.02), VolatilityQuote.Lognormal(0.3),
        };

        // Curve r = -0.5%: normal 60 bp, shifted lognormal 40% with a 2% shift.
        static readonly VolatilityQuote[] NegativeQuotes =
        {
            VolatilityQuote.Normal(0.0060), VolatilityQuote.ShiftedLognormal(0.40, 0.02),
        };

        // (expiry years, swap tenor years, strike, QuantLib helper market value for Normal / ShiftedLognormal / Lognormal), r = 3%.
        // strike = ATM (SwaptionHelper.swaptionStrike) + {0, +50, -100, 0, +100, 0} bp.
        static readonly (int Expiry, int Tenor, double Strike, double Normal, double Shifted, double Lognormal)[] Swaptions =
        {
            (1, 5, 0.030454793510116013, 0.015058830617382746, 0.031126522979617634, 0.016125866994964988),
            (2, 5, 0.035455038360207934, 0.011661374696096828, 0.03464518316605081, 0.014581625126225978),
            (5, 5, 0.020454793510116052, 0.014218387537404353, 0.036858508803726965, 0.010915533454180048),
            (1, 10, 0.030454906795855826, 0.028025494753008955, 0.057928679009588216, 0.030011432723250103),
            (5, 10, 0.040454906795855845, 0.026461373758053207, 0.09023540493657217, 0.0373861305681701),
            (10, 10, 0.030454918150738832, 0.06766143082790173, 0.13370977068144416, 0.07008882312787022),
        };

        // (cap length years, strike = fair rate of the semi-annual swap, helper market value for Normal / Shifted / Lognormal), r = 3%.
        static readonly (int Length, double Strike, double Normal, double Shifted, double Lognormal)[] Caps =
        {
            (2, 0.030226765546505923, 0.004744978206841001, 0.00975949936739572, 0.005041619809046547),
            (5, 0.030226490672206965, 0.020952058896381028, 0.04271508200826561, 0.022117267123092716),
            (10, 0.030226376658592433, 0.05685501637546096, 0.1142813251692068, 0.059391614162285944),
        };

        // Same on a flat curve at r = -0.5%, quotes Normal 60 bp and ShiftedLognormal 40% / 2% shift.
        static readonly (int Expiry, int Tenor, double Strike, double Normal, double Shifted)[] NegativeSwaptions =
        {
            (2, 5, -0.004987507131509581, 0.017373902547303567, 0.017159283419874063),
            (5, 5, -0.0009875140001230145, 0.018693206997879932, 0.021166256138713837),
            (1, 10, -0.010987510521912013, 0.005168957484198836, 0.002274623688250114),
        };

        static readonly (int Length, double Strike, double Normal, double Shifted)[] NegativeCaps =
        {
            (3, -0.004993737794328587, 0.007185933169443172, 0.007109133923961098),
            (7, -0.004993745636911455, 0.02848664691182557, 0.02774344824609019),
        };

        // (expiry years, tenor years, normal vol, ATM strike, helper market value): the calibration grid, r = 3%.
        static readonly (int Expiry, int Tenor, double Vol, double Strike, double Market)[] Grid =
        {
            (1, 5, 0.0095, 0.030454793510116013, 0.016830457748839532),
            (2, 5, 0.0092, 0.030455038360207937, 0.022380160386757986),
            (5, 5, 0.0085, 0.03045479351011605, 0.029870615354808484),
            (10, 5, 0.0075, 0.030455038360208027, 0.03209508413163241),
            (1, 10, 0.009, 0.030454906795855826, 0.029674053267891853),
            (5, 10, 0.007, 0.030454906795855847, 0.0457810051489436),
        };

        static HullWhite Curve(double rate, double a = 0.07, double sigma = 0.01) =>
            new HullWhite(a, sigma, t => Math.Exp(-rate * t), t => rate);

        /// <summary>
        /// QuantLib's SwaptionHelper quotes the out-of-the-money swaption: a payer above the forward swap rate, a receiver below (at
        /// the money both are the same price).
        /// </summary>
        static SwaptionType OutOfTheMoney(HullWhite curve, double expiry, double[] pay, double[] acc, double strike) =>
            strike >= curve.ForwardSwapRate(expiry, pay, acc) ? SwaptionType.Payer : SwaptionType.Receiver;

        static double Years(DateTime date) => (date - Today).TotalDays / 365.0;

        static (double Expiry, double[] PaymentTimes, double[] Accruals) Swap(int expiryYears, int tenorYears)
        {
            DateTime start = Today.AddYears(expiryYears);
            var times = new double[tenorYears];
            var accruals = new double[tenorYears];
            DateTime previous = start;
            for (int k = 1; k <= tenorYears; k++)
            {
                DateTime date = start.AddYears(k);
                times[k - 1] = Years(date);
                accruals[k - 1] = (date - previous).TotalDays / 365.0;
                previous = date;
            }

            return (Years(start), times, accruals);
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

        static void Close(double expected, double actual, double rel, string what)
        {
            Assert.True(Math.Abs(expected - actual) <= rel * Math.Abs(expected),
                $"{what}: expected {expected:R}, got {actual:R}, relative {(actual - expected) / expected:E2}");
        }

        [Fact]
        public void SwaptionTarget_MarketPriceMatchesQuantLibSwaptionHelperForEveryQuoteType()
        {
            // The target prices annuity * (Black | shifted Black | Bachelier)(S, K, vol sqrt(T)); the helper's marketValue() is
            // QuantLib's BlackSwaptionEngine / BachelierSwaptionEngine on the same swap, a payer when K is above the forward swap rate
            // and a receiver below (the OTM option is what is quoted; the two differ below the money, by the intrinsic value). Both reduce to a double-precision normal CDF
            // times the annuity of a flat curve: agreement is a few 1e-14; 1e-12 relative is asserted.
            var curve = Curve(0.03);
            double worst = 0.0;
            foreach (var s in Swaptions)
            {
                var (expiry, pay, acc) = Swap(s.Expiry, s.Tenor);
                double[] expected = { s.Normal, s.Shifted, s.Lognormal };
                for (int q = 0; q < Quotes.Length; q++)
                {
                    var target = HullWhiteCalibrationTarget.Swaption(curve, OutOfTheMoney(curve, expiry, pay, acc, s.Strike), expiry, pay, acc, s.Strike, Quotes[q]);
                    double error = Math.Abs(target.MarketPrice / expected[q] - 1.0);
                    worst = Math.Max(worst, error);
                    Close(expected[q], target.MarketPrice, 1e-12, $"{s.Expiry}Yx{s.Tenor}Y K={s.Strike:P3} {Quotes[q].Type}");
                }
            }

            _output.WriteLine($"swaption target market prices: worst relative difference to QuantLib {worst:E2}");
        }

        [Fact]
        public void SwaptionTarget_ModelPriceIsTheHullWhiteSwaption()
        {
            var curve = Curve(0.03);
            var (expiry, pay, acc) = Swap(2, 5);
            double strike = Swaptions[1].Strike;
            var target = HullWhiteCalibrationTarget.Swaption(curve, SwaptionType.Payer, expiry, pay, acc, strike, VolatilityQuote.Normal(0.0085));
            var model = Curve(0.03, 0.05, 0.012);
            Assert.Equal(model.Swaption(SwaptionType.Payer, expiry, pay, acc, strike), target.ModelPrice(model));
        }

        [Fact]
        public void CapTarget_MarketPriceMatchesQuantLibCapHelperForEveryQuoteType()
        {
            var curve = Curve(0.03);
            double worst = 0.0;
            foreach (var c in Caps)
            {
                var (starts, ends, accruals) = CapLegs(c.Length);
                // QuantLib's strike is the fair rate of the semi-annual swap over the same dates; recompute it from the curve.
                double annuity = 0.0;
                for (int i = 0; i < ends.Length; i++) annuity += accruals[i] * curve.DiscountFactor(ends[i]);
                double fair = (curve.DiscountFactor(starts[0]) - curve.DiscountFactor(ends[^1])) / annuity;
                Close(c.Strike, fair, 1e-13, $"{c.Length}Y fair rate");

                double[] expected = { c.Normal, c.Shifted, c.Lognormal };
                for (int q = 0; q < Quotes.Length; q++)
                {
                    var target = HullWhiteCalibrationTarget.Cap(curve, starts, ends, accruals, c.Strike, Quotes[q]);
                    worst = Math.Max(worst, Math.Abs(target.MarketPrice / expected[q] - 1.0));
                    Close(expected[q], target.MarketPrice, 1e-12, $"{c.Length}Y cap {Quotes[q].Type}");
                }
            }

            _output.WriteLine($"cap target market prices: worst relative difference to QuantLib {worst:E2}");
        }

        [Fact]
        public void Targets_OnANegativeRateCurveMatchQuantLibForNormalAndShiftedQuotes()
        {
            // A flat curve at -0.5%: negative forwards and strikes, where a lognormal quote has no meaning but the normal and
            // shifted ones (shift 2% > |F|, |K|) do.
            var curve = Curve(-0.005);
            foreach (var s in NegativeSwaptions)
            {
                var (expiry, pay, acc) = Swap(s.Expiry, s.Tenor);
                double[] expected = { s.Normal, s.Shifted };
                for (int q = 0; q < NegativeQuotes.Length; q++)
                {
                    var target = HullWhiteCalibrationTarget.Swaption(curve, OutOfTheMoney(curve, expiry, pay, acc, s.Strike), expiry, pay, acc, s.Strike, NegativeQuotes[q]);
                    Close(expected[q], target.MarketPrice, 1e-12, $"{s.Expiry}Yx{s.Tenor}Y K={s.Strike:P3} {NegativeQuotes[q].Type}");
                }
            }

            foreach (var c in NegativeCaps)
            {
                var (starts, ends, accruals) = CapLegs(c.Length);
                double[] expected = { c.Normal, c.Shifted };
                for (int q = 0; q < NegativeQuotes.Length; q++)
                {
                    var target = HullWhiteCalibrationTarget.Cap(curve, starts, ends, accruals, c.Strike, NegativeQuotes[q]);
                    Close(expected[q], target.MarketPrice, 1e-12, $"{c.Length}Y cap {NegativeQuotes[q].Type}");
                }
            }
        }

        [Fact]
        public void LognormalOverloads_AreUnchangedAndEqualToTheLognormalQuote()
        {
            var curve = Curve(0.03);
            var (expiry, pay, acc) = Swap(5, 5);
            double strike = Swaptions[2].Strike;
            var type = OutOfTheMoney(curve, expiry, pay, acc, strike);
            var legacy = HullWhiteCalibrationTarget.Swaption(curve, type, expiry, pay, acc, strike, 0.3);
            var quoted = HullWhiteCalibrationTarget.Swaption(curve, type, expiry, pay, acc, strike, VolatilityQuote.Lognormal(0.3));
            Assert.Equal(legacy.MarketPrice, quoted.MarketPrice);
            Close(Swaptions[2].Lognormal, legacy.MarketPrice, 1e-12, "legacy overload vs QuantLib lognormal helper");

            var (starts, ends, accruals) = CapLegs(5);
            var legacyCap = HullWhiteCalibrationTarget.Cap(curve, starts, ends, accruals, Caps[1].Strike, 0.3);
            var quotedCap = HullWhiteCalibrationTarget.Cap(curve, starts, ends, accruals, Caps[1].Strike, VolatilityQuote.Lognormal(0.3));
            Assert.Equal(legacyCap.MarketPrice, quotedCap.MarketPrice);
            Close(Caps[1].Lognormal, legacyCap.MarketPrice, 1e-12, "legacy cap overload vs QuantLib lognormal helper");
        }

        [Fact]
        public void VolatilityQuote_ExposesItsTypeAndValidates()
        {
            Assert.Equal(VolatilityQuoteType.Normal, VolatilityQuote.Normal(0.01).Type);
            var shifted = VolatilityQuote.ShiftedLognormal(0.3, 0.02);
            Assert.Equal(VolatilityQuoteType.ShiftedLognormal, shifted.Type);
            Assert.Equal(0.02, shifted.Shift);
            Assert.Equal(0.3, shifted.Volatility);
            Assert.Equal(VolatilityQuoteType.Lognormal, VolatilityQuote.Lognormal(0.3).Type);
            Assert.Equal(0.0, VolatilityQuote.Lognormal(0.3).Shift);
            Assert.Equal(default, new VolatilityQuote().Type);
            Assert.Throws<ArgumentOutOfRangeException>(() => VolatilityQuote.Normal(-0.01));
            Assert.Throws<ArgumentOutOfRangeException>(() => VolatilityQuote.Lognormal(double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => VolatilityQuote.ShiftedLognormal(0.3, double.PositiveInfinity));

            // the undiscounted price is the model formula of the quote
            Assert.Equal(BachelierKernels.NormalisedPrice(1, 0.03, 0.025, 0.0085 * Math.Sqrt(2.0)), VolatilityQuote.Normal(0.0085).UndiscountedPrice(1, 0.03, 0.025, 2.0));
            Assert.Equal(Black76Kernels.NormalisedPrice(-1, 0.05, 0.045, 0.3 * Math.Sqrt(2.0)), shifted.UndiscountedPrice(-1, 0.03, 0.025, 2.0));
            Assert.Equal(Black76Kernels.NormalisedPrice(1, 0.03, 0.025, 0.3 * Math.Sqrt(2.0)), VolatilityQuote.Lognormal(0.3).UndiscountedPrice(1, 0.03, 0.025, 2.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => shifted.UndiscountedPrice(1, -0.03, 0.025, 2.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => shifted.UndiscountedPrice(1, 0.03, -0.03, 2.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => shifted.UndiscountedPrice(0, 0.03, 0.03, 2.0));

            var curve = Curve(0.03);
            var (expiry, pay, acc) = Swap(1, 5);
            Assert.Throws<ArgumentNullException>(() => HullWhiteCalibrationTarget.Swaption(null, SwaptionType.Payer, expiry, pay, acc, 0.03, VolatilityQuote.Normal(0.01)));
            Assert.Throws<ArgumentOutOfRangeException>(() => HullWhiteCalibrationTarget.Swaption(curve, SwaptionType.Payer, expiry, pay, acc, -0.03, shifted));
        }

        [Fact]
        public void Calibration_ToANormalVolatilitySwaptionGridMatchesQuantLibJamshidianLevenbergMarquardt()
        {
            // QuantLib 1.44: HullWhite(curve, a = 0.1, sigma = 0.01) calibrated with model.calibrate(helpers, LevenbergMarquardt(1e-14, 1e-14,
            // 1e-14), EndCriteria(2000, 200, 1e-14, 1e-14, 1e-14)) on the six SwaptionHelpers of the grid (ql.Normal volatility,
            // ATM strikes, JamshidianSwaptionEngine, RelativePriceError): a = 0.06941348170759772, sigma = 0.011450682865122797,
            // relative price errors of -7.1% ... +4.8% (the grid is not generated by a Hull-White model, so the fit is not exact:
            // this checks that both optimisers find the same minimum of the same least-squares objective sum (model / market - 1)^2).
            // Differences in set-up: QuantLib's relative error is |model - market| / market, the library's is signed; the squares are
            // identical. The library starts from (a, sigma) = (0.03, 0.005) and stops on LevenbergMarquardt's default tolerances.
            const double qlA = 0.06941348170759772, qlSigma = 0.011450682865122797;
            var curve = Curve(0.03, 0.03, 0.005);
            var targets = new List<HullWhiteCalibrationTarget>();
            foreach (var g in Grid)
            {
                var (expiry, pay, acc) = Swap(g.Expiry, g.Tenor);
                var target = HullWhiteCalibrationTarget.Swaption(curve, SwaptionType.Payer, expiry, pay, acc, g.Strike, VolatilityQuote.Normal(g.Vol));
                Close(g.Market, target.MarketPrice, 1e-12, $"{g.Expiry}Yx{g.Tenor}Y market price");
                targets.Add(target);
            }

            var result = HullWhiteCalibrator.Calibrate(curve, targets);
            _output.WriteLine($"a = {result.Model.MeanReversion:R} (QuantLib {qlA:R}), sigma = {result.Model.Volatility:R} (QuantLib {qlSigma:R}), RMS {result.RootMeanSquareRelativeError:R}");
            // Both stop on a tolerance of their own (QuantLib 1e-14 on the step, the library's LevenbergMarquardt defaults): the minimum
            // is found to 3e-8 relative on a (2.6e-8) and 8e-9 on sigma; 1e-6 is asserted.
            Close(qlA, result.Model.MeanReversion, 1e-6, "mean reversion");
            Close(qlSigma, result.Model.Volatility, 1e-6, "sigma");
        }
    }
}
