using System;
using System.Linq;
using Xunit;

namespace InFine.QuantFinance.Benchmarks.Tests
{
    public class Lot2Tests
    {
        [Fact]
        public void GateRejectsNaNInfinityMismatchAndLength()
        {
            foreach (double value in new[] { double.NaN, double.PositiveInfinity, 1.01 })
                Assert.Throws<InvalidOperationException>(() => Lot2Data.Error(new[] { 1.0 }, new[] { value }, 1e-8));
            Assert.Throws<InvalidOperationException>(() => Lot2Data.Error(new[] { 1.0 }, Array.Empty<double>(), 1e-8));
            Assert.InRange(Lot2Data.Error(new[] { 1.0 }, new[] { 1.0 + 1e-9 }, 1e-8), 0, 1e-8);
        }

        [Fact]
        public void ChecksumDetectsShapeTypeAndDataChanges()
        {
            var a = new double[] { 1, 2 };
            Assert.Equal(Lot2Data.Checksum(a), Lot2Data.Checksum((double[])a.Clone()));
            Assert.NotEqual(Lot2Data.Checksum(a), Lot2Data.Checksum(new int[] { 1, 2 }));
            Assert.NotEqual(Lot2Data.Checksum(a), Lot2Data.Checksum(new double[] { 1 }, new double[] { 2 }));
            Assert.NotEqual(Lot2Data.Checksum(a), Lot2Data.Checksum(new double[] { 1, 3 }));
        }

        [Fact]
        public void DatasetsRepeatAndParallelCpuPreservesEveryOutput()
        {
            foreach (var build in new Func<int, Lot2Data>[] { Lot2Data.Hedge, Lot2Data.Merton, Lot2Data.Sabr })
            {
                var a = build(67); var b = build(67);
                Assert.Equal(Lot2Data.Checksum(a.Inputs), Lot2Data.Checksum(b.Inputs));
                a.Cpu(1); b.Cpu(2);
                Assert.Equal(0, a.NonConverged()); Assert.Equal(0, b.NonConverged());
                for (int i = 0; i < a.Outputs.Length; ++i)
                    if (a.Outputs[i] is double[] values)
                        Assert.Equal(0, Lot2Data.Error(values, (double[])b.Outputs[i], 0));
                    else Assert.True(((int[])a.Outputs[i]).SequenceEqual((int[])b.Outputs[i]));
                var before = Lot2Data.Checksum(b.Outputs);
                b.Cpu(2);
                Assert.Equal(before, Lot2Data.Checksum(b.Outputs));
            }
        }
    }
}
