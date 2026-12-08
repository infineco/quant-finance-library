using System;
using Xunit;

namespace InFine.QuantFinance.Pde.Tests
{
    internal static class Approx
    {
        /// <summary>Fails with the actual error and the tolerance when <c>|actual - expected| &gt; tolerance</c> (or either is NaN).</summary>
        public static void Close(double expected, double actual, double tolerance, string what)
        {
            var error = Math.Abs(actual - expected);
            Assert.True(error <= tolerance, $"{what}: expected {expected:R}, got {actual:R}, error {error:E3} > tolerance {tolerance:E3}");
        }
    }
}
