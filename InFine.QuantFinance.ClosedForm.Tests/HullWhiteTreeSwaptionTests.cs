using System;
using System.Linq;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    public class HullWhiteTreeSwaptionTests
    {
        static double D(double t) => Math.Exp(-0.03 * t);

        [Theory]
        [InlineData(1.0, 2)]
        [InlineData(2.0, 5)]
        [InlineData(5.0, 10)]
        public void EuropeanConvergesToJamshidian(double expiry, int tenor)
        {
            var resets = Enumerable.Range(0, tenor).Select(i => expiry + i).ToArray();
            var payments = resets.Select(t => t + 1).ToArray();
            var accruals = Enumerable.Repeat(1.0, tenor).ToArray();
            var model = new HullWhite(0.1, 0.01, D, _ => 0.03);
            foreach (int steps in new[] { 20, 80, 160 })
            {
                var tree = new HullWhiteTree(0.1, 0.01, D, resets.Concat(payments).ToArray(), 1.0 / steps);
                foreach (double strike in new[] { 0.02, 0.03, 0.04 })
                    foreach (var type in new[] { SwaptionType.Payer, SwaptionType.Receiver })
                    {
                        double expected = model.Swaption(type, expiry, payments, accruals, strike);
                        double actual = HullWhiteTreeSwaption.Price(tree, type, resets, payments, accruals, new[] { expiry }, strike);
                        double tolerance = steps == 20 ? 4e-4 : 1e-4;
                        Assert.True(Math.Abs(actual - expected) < tolerance, $"expiry={expiry}, tenor={tenor}, steps={steps}, K={strike}, {type}: {actual} vs {expected}");
                    }
            }
        }

        [Theory]
        [InlineData(0.1, 0.01)]
        [InlineData(1e-10, 0.01)]
        [InlineData(0.1, 1e-7)]
        [InlineData(0.0, 0.0)]
        public void AdditionalExerciseDatesIncreaseValueOnIrregularSchedule(double a, double sigma)
        {
            double[] resets = { 0.37, 1.13, 1.89, 2.67 }, payments = { 1.13, 1.89, 2.67, 3.41 }, accruals = { 0.75, 0.75, 0.8, 0.75 };
            var tree = new HullWhiteTree(a, sigma, D, resets.Concat(payments).ToArray(), 0.025);
            foreach (var type in new[] { SwaptionType.Payer, SwaptionType.Receiver })
            {
                double previous = 0;
                for (int n = 1; n <= resets.Length; n++)
                {
                    double v = HullWhiteTreeSwaption.Price(tree, type, resets, payments, accruals, resets.Take(n).ToArray(), 0.03);
                    Assert.True(v + 1e-14 >= previous);
                    previous = v;
                }
                if (sigma == 0)
                {
                    double expected = resets.Select((t, i) => Math.Max(0, (int)type * (D(t) - D(payments.Last()) - 0.03 * payments.Skip(i).Select((p, k) => accruals[i + k] * D(p)).Sum()))).Max();
                    Assert.InRange(Math.Abs(previous - expected), 0, 1e-13);
                }
            }
        }

        [Theory]
        [InlineData(-0.02, -0.01)]
        [InlineData(0.03, 0.04)]
        public void ImmediateExerciseAndNotionalScaling(double rate, double strike)
        {
            double Discount(double t) => Math.Exp(-rate * t);
            var tree = new HullWhiteTree(0.1, 0.01, Discount, new[] { 0.0, 1.0, 2.0 });
            foreach (var type in new[] { SwaptionType.Payer, SwaptionType.Receiver })
            {
                double expected = 123 * Math.Max(0, (int)type * (1 - Discount(2) - strike * (Discount(1) + Discount(2))));
                double actual = HullWhiteTreeSwaption.Price(tree, type, new[] { 0.0, 1.0 }, new[] { 1.0, 2.0 }, new[] { 1.0, 1.0 }, new[] { 0.0 }, strike, 123);
                Assert.InRange(Math.Abs(actual - expected), 0, 1e-11);
            }
        }

        [Fact]
        public void MultiExerciseMatchesIndependentFinancePyReference()
        {
            // FinancePy 8afc72a2, 1600 total steps; regenerate with the sample Python script.
            // Both algorithms converge to the same limit but use different OU discretizations.
            double[] resets = { 1, 2, 3, 4 }, payments = { 2, 3, 4, 5 }, accruals = { 1, 1, 1, 1 };
            var tree = new HullWhiteTree(0.1, 0.01, D, resets.Concat(payments).ToArray(), 1.0 / 320);
            foreach (var (type, expected) in new[] { (SwaptionType.Payer, 0.0170582221), (SwaptionType.Receiver, 0.0154072012) })
            {
                double actual = HullWhiteTreeSwaption.Price(tree, type, resets, payments, accruals, resets, 0.03);
                Assert.InRange(Math.Abs(actual - expected), 0, 5e-6);
            }
        }

        [Fact]
        public void RejectsIncompatibleSchedulesAndInvalidInputs()
        {
            var tree = new HullWhiteTree(0.1, 0.01, D, new[] { 1.0, 2.0, 3.0 });
            double Price(double[] r, double[] p, double[] tau, double[] e) => HullWhiteTreeSwaption.Price(tree, SwaptionType.Payer, r, p, tau, e, 0.03);
            Assert.Throws<ArgumentException>(() => Price(new[] { 1.0, 1.5 }, new[] { 2.0, 3.0 }, new[] { 1.0, 1.0 }, new[] { 1.0 }));
            Assert.Throws<ArgumentException>(() => Price(new[] { 1.0 }, new[] { 2.0 }, new[] { 1.0 }, new[] { 1.5 }));
            Assert.Throws<ArgumentException>(() => Price(new[] { 1.0 }, new[] { 2.0 }, new[] { 1.0 }, new[] { 1.0, 1.0 }));
            Assert.Throws<ArgumentException>(() => Price(new[] { 1.0 }, new[] { 2.0 }, new[] { 0.0 }, new[] { 1.0 }));
            Assert.Throws<ArgumentException>(() => tree.Level(1.12345));
            Assert.Throws<ArgumentException>(() => tree.Rollback(0, new[] { 1.0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new HullWhiteTree(-1, 0.01, D, new[] { 1.0 }));
            Assert.Throws<ArgumentException>(() => new HullWhiteTree(0.1, 0.01, _ => double.NaN, new[] { 1.0 }));
            Assert.Throws<ArgumentException>(() => new HullWhiteTree(0.1, 0.01, _ => 0.99, new[] { 1.0 }));
        }
    }
}
