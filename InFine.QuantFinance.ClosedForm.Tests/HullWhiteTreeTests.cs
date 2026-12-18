using System;
using System.Linq;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.ClosedForm.Tests
{
    public class HullWhiteTreeTests
    {
        [Theory]
        [InlineData(0.1, 0.01)]
        [InlineData(0.0, 0.000001)]
        [InlineData(0.1, 0.0)]
        public void FitsCurveAndHasValidTransitions(double a, double sigma)
        {
            double D(double t) => Math.Exp(-0.02 * t - 0.001 * t * t);
            var tree = new HullWhiteTree(a, sigma, D, new[] { 0.37, 1.13, 2.0 }, 0.04);
            for (int i = 0; i <= tree.StepCount; i++)
            {
                Assert.InRange(Math.Abs(Enumerable.Range(0, tree.NodeCount(i)).Sum(j => tree.StatePrice(i, j)) - D(tree.Time(i))), 0, 2e-13);
                if (i == tree.StepCount) continue;
                for (int j = 0; j < tree.NodeCount(i); j++)
                {
                    var p = tree.Transition(i, j);
                    Assert.InRange(p.Down, 0, 1); Assert.InRange(p.Middle, 0, 1); Assert.InRange(p.Up, 0, 1);
                    Assert.InRange(Math.Abs(p.Down + p.Middle + p.Up - 1), 0, 2e-16);
                    double mean = p.Middle * tree.State(i + 1, p.Center);
                    double second = p.Middle * Math.Pow(tree.State(i + 1, p.Center), 2);
                    if (p.Down > 0) { mean += p.Down * tree.State(i + 1, p.Center - 1); second += p.Down * Math.Pow(tree.State(i + 1, p.Center - 1), 2); }
                    if (p.Up > 0) { mean += p.Up * tree.State(i + 1, p.Center + 1); second += p.Up * Math.Pow(tree.State(i + 1, p.Center + 1), 2); }
                    double dt = tree.Time(i + 1) - tree.Time(i);
                    double expectedMean = tree.State(i, j) * Math.Exp(-a * dt);
                    double variance = sigma * sigma * (a == 0 ? dt : (1 - Math.Exp(-2 * a * dt)) / (2 * a));
                    Assert.InRange(Math.Abs(mean - expectedMean), 0, 1e-14);
                    Assert.InRange(Math.Abs(second - mean * mean - variance), 0, 1e-14);
                }
            }
            foreach (double t in new[] { 0.37, 1.13, 2.0 })
            {
                int level = tree.Level(t);
                var v = Enumerable.Repeat(1.0, tree.NodeCount(level)).ToArray();
                for (int i = level - 1; i >= 0; i--) v = tree.Rollback(i, v);
                Assert.InRange(Math.Abs(v[0] - D(t)), 0, 2e-13);
            }
        }
    }
}
