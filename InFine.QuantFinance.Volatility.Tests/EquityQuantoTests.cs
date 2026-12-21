using System;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.Volatility.Tests
{
    public class EquityQuantoTests
    {
        static readonly DateOnly Today = new(2026, 1, 1);
        static EquityQuanto Model(double spot = 100, double equityVol = .23, double fxVol = .14,
            double correlation = .45, bool inverse = false, double conversion = 1.12) => new(
            inverse ? new FxPair("EUR", "USD") : new FxPair("USD", "EUR"),
            inverse ? FxCurrency.Base : FxCurrency.Quote,
            new FlatForward(Today, .04, DayCounter.Actual365Fixed),
            new FlatForward(Today, .025, DayCounter.Actual365Fixed),
            spot, .01, equityVol, fxVol, correlation, conversion);

        static void Close(double expected, double actual, double tolerance = 2e-11) =>
            Assert.True(Math.Abs(expected - actual) <= tolerance,
                $"expected {expected:R}, actual {actual:R}, tolerance {tolerance:R}");

        [Fact]
        public void IndependentErfcReferenceAndParity()
        {
            // Python stdlib math.erfc fixture; derivation and reproduction in docs/equity-quanto.md.
            var m = Model();
            Close(100.07652926871305, m.AdjustedForward(1.5));
            Close(9.69208413560435, m.Option(OptionType.Call, 105, 1.5).Price);
            Close(14.885244266494455, m.Option(OptionType.Put, 105, 1.5).Price);
            Close(-5.1931601308900985, m.Forward(105, 1.5).Price);
            foreach (double rho in new[] { -1.0, -.45, 0, .45, 1 })
            {
                var model = Model(correlation: rho);
                Close(model.Forward(105, 1.5).Price,
                    model.Option(OptionType.Call, 105, 1.5).Price - model.Option(OptionType.Put, 105, 1.5).Price);
            }
        }

        [Fact]
        public void QuotationInversionAndLimits()
        {
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
            {
                var direct = Model().Option(type, 105, 1.5);
                var inverse = Model(correlation: -.45, inverse: true).Option(type, 105, 1.5);
                Close(direct.Price, inverse.Price);
                Close(direct.EquityDelta, inverse.EquityDelta);
                Close(direct.FxVolatilitySensitivity, inverse.FxVolatilitySensitivity);
                Close(direct.CorrelationSensitivity, -inverse.CorrelationSensitivity);
                Close(Model(correlation: 0).Option(type, 105, 1.5).Price,
                    Model(fxVol: 0).Option(type, 105, 1.5).Price);
                Close(2 * direct.Price, Model(conversion: 2.24).Option(type, 105, 1.5).Price);
                Close(1.12 * Math.Max((int)type * (100 - 105), 0), Model().Option(type, 105, 0).Price);
                Close(1.12 * Math.Exp(-.04 * 1.5) * Math.Max((int)type * (100 * Math.Exp(.015 * 1.5) - 105), 0),
                    Model(equityVol: 0).Option(type, 105, 1.5).Price);
            }
            Close(100 * Math.Exp(.015 * 1.5), Model(correlation: 0).AdjustedForward(1.5));
            Close(100 * Math.Exp(.015 * 1.5), Model(fxVol: 0).AdjustedForward(1.5));
            Close(0, Model(spot: 0).Option(OptionType.Call, 105, 1.5).Price);
            Close(1.12 * 105 * Math.Exp(-.06), Model(spot: 0).Option(OptionType.Put, 105, 1.5).Price);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnalyticSensitivitiesMatchCentralDifferences(bool inverse)
        {
            const double h = 1e-5;
            foreach (int kind in new[] { -1, 0, 1 })
            {
                EquityQuantoResult Value(EquityQuanto m) => kind == 0 ? m.Forward(105, 1.5) : m.Option((OptionType)kind, 105, 1.5);
                var result = Value(Model(inverse: inverse));
                Close((Value(Model(spot: 100 + h, inverse: inverse)).Price - Value(Model(spot: 100 - h, inverse: inverse)).Price) / (2 * h), result.EquityDelta, 2e-8);
                Close((Value(Model(fxVol: .14 + h, inverse: inverse)).Price - Value(Model(fxVol: .14 - h, inverse: inverse)).Price) / (2 * h), result.FxVolatilitySensitivity, 2e-8);
                Close((Value(Model(correlation: .45 + h, inverse: inverse)).Price - Value(Model(correlation: .45 - h, inverse: inverse)).Price) / (2 * h), result.CorrelationSensitivity, 2e-8);
            }
        }

        [Fact]
        public void SeededJointDomesticMeasureMonteCarlo()
        {
            const int count = 400000;
            const double t = 1.5, rho = .45, vs = .23, vx = .14, x0 = 1.09;
            var rng = new System.Random(43042);
            var sums = new double[4];
            var squares = new double[4];
            for (int i = 0; i < count; ++i)
            {
                double radius = Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble()));
                double angle = 2 * Math.PI * rng.NextDouble();
                double zs = radius * Math.Cos(angle), zx = rho * zs + Math.Sqrt(1 - rho * rho) * radius * Math.Sin(angle);
                double s = 100 * Math.Exp((.025 - .01 - rho * vs * vx - .5 * vs * vs) * t + vs * Math.Sqrt(t) * zs);
                double x = x0 * Math.Exp((.04 - .025 - .5 * vx * vx) * t + vx * Math.Sqrt(t) * zx);
                double df = Math.Exp(-.04 * t);
                double[] values = { df * 1.12 * Math.Max(s - 105, 0), df * 1.12 * Math.Max(105 - s, 0), df * 1.12 * (s - 105), df * x * s };
                for (int j = 0; j < values.Length; ++j) { sums[j] += values[j]; squares[j] += values[j] * values[j]; }
            }
            // Also check the domestic tradable X*S martingale with dividends; catches drift/sign mistakes.
            double[] expected = { Model().Option(OptionType.Call, 105, t).Price, Model().Option(OptionType.Put, 105, t).Price,
                Model().Forward(105, t).Price, x0 * 100 * Math.Exp(-.01 * t) };
            for (int j = 0; j < sums.Length; ++j)
            {
                double mean = sums[j] / count;
                double se = Math.Sqrt((squares[j] - sums[j] * mean) / (count - 1) / count);
                Close(expected[j], mean, 5 * se);
            }
        }

        [Fact]
        public void NonFlatCurvesKeepDomesticAndForeignRoles()
        {
            var domestic = new InterpolatedDiscountCurve(Today, DayCounter.Actual365Fixed,
                new[] { 1.0, 2.0 }, new[] { .98, .93 }, CurveInterpolation.LogLinearDiscount);
            var foreign = new InterpolatedDiscountCurve(Today, DayCounter.Actual365Fixed,
                new[] { 1.0, 2.0 }, new[] { .99, .95 }, CurveInterpolation.LogLinearDiscount);
            var m = new EquityQuanto(new FxPair("USD", "EUR"), FxCurrency.Quote,
                domestic, foreign, 100, .01, .23, .14, .45, 1.12);
            double f = 100 * Math.Exp(-(.01 + .45 * .23 * .14) * 1.5) / Math.Sqrt(.99 * .95);
            Close(f, m.AdjustedForward(1.5));
            Close(1.12 * Math.Sqrt(.98 * .93) * (f - 105), m.Forward(105, 1.5).Price);
        }

        [Fact]
        public void RejectsInvalidInputs()
        {
            foreach (double bad in new[] { -1.0, double.NaN, double.PositiveInfinity })
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => Model(equityVol: bad));
                Assert.Throws<ArgumentOutOfRangeException>(() => Model(fxVol: bad));
                Assert.Throws<ArgumentOutOfRangeException>(() => Model(spot: bad));
                Assert.Throws<ArgumentOutOfRangeException>(() => Model(conversion: bad));
                Assert.Throws<ArgumentOutOfRangeException>(() => Model().AdjustedForward(bad));
                Assert.Throws<ArgumentOutOfRangeException>(() => Model().Forward(bad, 1));
            }
            foreach (double bad in new[] { -1.01, 1.01, double.NaN, double.PositiveInfinity })
                Assert.Throws<ArgumentOutOfRangeException>(() => Model(correlation: bad));
            Assert.Throws<ArgumentOutOfRangeException>(() => Model(conversion: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Model().Option((OptionType)0, 100, 1));
        }
    }
}
