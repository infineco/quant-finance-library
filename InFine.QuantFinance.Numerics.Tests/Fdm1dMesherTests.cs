using System;
using InFine.QuantFinance.Numerics;
using Xunit;

namespace InFine.QuantFinance.Numerics.Tests
{
    /// <summary>Finite-difference grids against QuantLib 1.44 and against their defining properties.</summary>
    public class Fdm1dMesherTests
    {
        // QuantLib 1.44 (python), ql.Concentrating1dMesher(start, end, size, (point, density), requireCPoint).locations():
        // columns are start, end, size, point, density, requireCPoint, then the nodes.
        public static readonly object[][] QuantLibConcentrating =
        {
            new object[] { 0.0, 200.0, 11, 100.0, 0.1, true, new[] { 0.0, 37.97739102902686, 62.45030702643253, 78.74735135994378, 90.41695631808501, 100.0, 109.583043681915, 121.25264864005624, 137.54969297356746, 162.02260897097312, 200.0 } },
            new object[] { 0.0, 200.0, 11, 100.0, 0.1, false, new[] { 0.0, 37.97739102902686, 62.45030702643253, 78.74735135994378, 90.41695631808501, 100.0, 109.583043681915, 121.25264864005624, 137.54969297356746, 162.02260897097312, 200.0 } },
            new object[] { 0.0, 5.0, 15, 1.3, 0.05, true, new[] { 0.0, 0.4310012781389019, 0.726875110743543, 0.9336292469561447, 1.0834135134418341, 1.1995190437802876, 1.3, 1.4090994770766778, 1.5380712717889569, 1.7104074167224268, 1.957498700393937, 2.324352455612773, 2.877790582399572, 3.7186210639074524, 5.0 } },
            new object[] { -3.0, 4.0, 13, 0.2, 0.3, true, new[] { -3.0, -2.2893043731412073, -1.6798371641188352, -1.1468141794215614, -0.6685598561919345, -0.22562581801350462, 0.20000000000000037, 0.6783117829903836, 1.181123707109914, 1.7341908625328881, 2.365842518668144, 3.1084332092531173, 4.0 } },
            new object[] { 0.0, 10.0, 12, 2.0, 1.0, true, new[] { 0.0, 1.0049145082316555, 2.0, 2.8149753112339124, 3.6353546060073394, 4.46657770089387, 5.314156316138905, 6.18371062308027, 7.08100651069233, 8.011993818362724, 8.982845788417682, 10.0 } },
            new object[] { 0.0, 10.0, 12, 9.7, 0.01, true, new[] { 0.0, 4.67930836041106, 7.101820162393339, 8.35645236996782, 9.007161077514324, 9.346439287421424, 9.526792262197317, 9.629288508333662, 9.7, 9.764395487535205, 9.853184284688275, 10.0 } },
            new object[] { 50.0, 400.0, 17, 100.0, 0.02, false, new[] { 50.0, 68.17339910539235, 79.9482744174433, 87.69188532704027, 92.96103266300912, 96.81504301543914, 100.02873921324218, 103.24821323634112, 107.12071865752746, 112.4247966147429, 120.22679626425976, 132.09525709788198, 150.41625324541516, 178.8730976109266, 223.1868471291199, 292.2664827371448, 400.0 } },
            // concentration point on the left end with requireCPoint: QuantLib leaves the grid as the plain sinh grid
            new object[] { 0.0, 10.0, 12, 0.0, 0.1, true, new[] { 0.0, 0.2759531935187325, 0.572534759275706, 0.9119151054456669, 1.3194639841299332, 1.8256469604034236, 2.468302809465966, 3.2954720845233547, 4.368988299775387, 5.769100180774508, 7.600470509959123, 10.0 } },
        };

        [Theory]
        [MemberData(nameof(QuantLibConcentrating))]
        public void ConcentratingMatchesQuantLib(double start, double end, int size, double point, double density, bool requirePoint, double[] expected)
        {
            var mesher = Fdm1dMesher.Concentrating(start, end, size, point, density, requirePoint);
            Assert.Equal(size, mesher.Size);
            for (int i = 0; i < size; i++)
            {
                // Same formula evaluated in a different operation order (QuantLib interpolates t through its own helper), and the
                // required node is set to the point exactly here but to within an ulp there: observed differences are below 6e-14
                // on grids up to 400; 1e-12 relative to max(1, |x|) is tight enough to catch any change of algorithm.
                double tol = 1e-12 * Math.Max(1.0, Math.Abs(expected[i]));
                Assert.True(Math.Abs(expected[i] - mesher.Locations[i]) < tol, $"node {i}: expected {expected[i]:R}, got {mesher.Locations[i]:R}");
            }
        }

        [Fact]
        public void UniformMatchesQuantLib()
        {
            // QuantLib 1.44, ql.Uniform1dMesher(-1.5, 2.5, 9).locations()
            double[] expected = { -1.5, -1.0, -0.5, 0.0, 0.5, 1.0, 1.5, 2.0, 2.5 };
            var mesher = Fdm1dMesher.Uniform(-1.5, 2.5, 9);
            // 0.5 spacing is exact in binary: the nodes agree to the last bit.
            Assert.Equal(expected, mesher.Locations.ToArray());
        }

        [Fact]
        public void SpacingsMatchQuantLibAndNodeDifferences()
        {
            // QuantLib 1.44, Concentrating1dMesher(0, 200, 11, (100, 0.1), True): dplus(i) for i = 0..9, symmetric about the point.
            double[] dplus = { 37.97739102902686, 24.47291599740567, 16.297044333511245, 11.669604958141235, 9.583043681914987,
                9.583043681915001, 11.669604958141235, 16.297044333511224, 24.472915997405664, 37.977391029026876 };
            var m = Fdm1dMesher.Concentrating(0.0, 200.0, 11, 100.0, 0.1, true);
            for (int i = 0; i < 10; i++)
            {
                // QuantLib sums its own node roundings: the spacings agree to about 1e-14 relative; 1e-12 relative is the bar.
                Assert.True(Math.Abs(dplus[i] - m.Dplus[i]) < 1e-12 * dplus[i], $"dplus[{i}]: {dplus[i]:R} vs {m.Dplus[i]:R}");
                Assert.Equal(m.Dplus[i], m.Dminus[i + 1]);
                Assert.Equal(m.Locations[i + 1] - m.Locations[i], m.Dplus[i]);
            }
            Assert.True(double.IsNaN(m.Dplus[10]));
            Assert.True(double.IsNaN(m.Dminus[0]));
        }

        [Theory]
        [MemberData(nameof(QuantLibConcentrating))]
        public void ConcentratingIsStrictlyIncreasingWithExactEndpoints(double start, double end, int size, double point, double density, bool requirePoint, double[] ignored)
        {
            Assert.NotNull(ignored);
            var m = Fdm1dMesher.Concentrating(start, end, size, point, density, requirePoint);
            Assert.Equal(start, m.Locations[0]);
            Assert.Equal(end, m.Locations[size - 1]);
            Assert.Equal(start, m.Start);
            Assert.Equal(end, m.End);
            for (int i = 0; i < size - 1; i++) Assert.True(m.Locations[i + 1] > m.Locations[i], $"not increasing at {i}");
        }

        [Theory]
        [InlineData(0.0, 200.0, 101, 100.0, 0.1)]
        [InlineData(0.0, 5.0, 40, 1.3, 0.05)]
        [InlineData(-3.0, 4.0, 41, 0.2, 0.3)]
        [InlineData(0.0, 10.0, 12, 9.7, 0.01)]
        [InlineData(0.0, 10.0, 12, 0.3, 5.0)]
        [InlineData(0.0, 10.0, 3, 4.0, 0.1)]
        [InlineData(0.0, 10.0, 200, 0.0, 0.1)]
        [InlineData(0.0, 10.0, 200, 10.0, 0.1)]
        public void RequiredPointIsAnExactNode(double start, double end, int size, double point, double density)
        {
            var m = Fdm1dMesher.Concentrating(start, end, size, point, density, true);
            Assert.Contains(point, m.Locations.ToArray());
            for (int i = 0; i < size - 1; i++) Assert.True(m.Locations[i + 1] > m.Locations[i]);
        }

        [Fact]
        public void WithoutRequirePointNoNodeNeedsToHitThePoint()
        {
            // 11 intervals and a point off the natural node positions: the plain grid misses it, the required one hits it.
            var off = Fdm1dMesher.Concentrating(0.0, 10.0, 12, 3.3, 0.1, false);
            Assert.DoesNotContain(3.3, off.Locations.ToArray());
            var on = Fdm1dMesher.Concentrating(0.0, 10.0, 12, 3.3, 0.1, true);
            Assert.Contains(3.3, on.Locations.ToArray());
        }

        [Fact]
        public void SymmetricConfigurationIsSymmetric()
        {
            var m = Fdm1dMesher.Concentrating(0.0, 200.0, 101, 100.0, 0.1, true);
            for (int i = 0; i < 101; i++)
                Assert.Equal(200.0, m.Locations[i] + m.Locations[100 - i], 10);
        }

        [Fact]
        public void SmallerDensityConcentratesMoreAroundThePoint()
        {
            double Narrowest(double density) => MinSpacing(Fdm1dMesher.Concentrating(0.0, 200.0, 101, 100.0, density, true));
            double d1 = Narrowest(0.01), d2 = Narrowest(0.1), d3 = Narrowest(1.0), d4 = Narrowest(100.0);
            Assert.True(d1 < d2 && d2 < d3 && d3 < d4, $"{d1} {d2} {d3} {d4}");
            // A very large density is the uniform grid (spacing 2 for 100 intervals on [0, 200]): sinh(x) ~ x for small x.
            Assert.Equal(2.0, d4, 3);
            // The spacing is smallest at the point and grows monotonically away from it.
            var m = Fdm1dMesher.Concentrating(0.0, 200.0, 101, 100.0, 0.1, true);
            for (int i = 50; i < 99; i++) Assert.True(m.Dplus[i + 1] > m.Dplus[i]);
            for (int i = 1; i < 50; i++) Assert.True(m.Dplus[i - 1] > m.Dplus[i]);
        }

        private static double MinSpacing(Fdm1dMesher m)
        {
            double min = double.MaxValue;
            for (int i = 0; i < m.Size - 1; i++) min = Math.Min(min, m.Dplus[i]);
            return min;
        }

        [Fact]
        public void UniformGridHasEqualSpacingAndExactEndpoints()
        {
            var m = Fdm1dMesher.Uniform(0.0, 1.0, 101);
            Assert.Equal(0.0, m.Locations[0]);
            Assert.Equal(1.0, m.Locations[100]);
            for (int i = 0; i < 101; i++) Assert.Equal(i / 100.0, m.Locations[i], 15);
            for (int i = 0; i < 100; i++) Assert.Equal(0.01, m.Dplus[i], 14);
            Assert.Equal(2, Fdm1dMesher.Uniform(3.0, 4.0, 2).Size);
        }

        [Fact]
        public void LargeDensityApproachesUniformGrid()
        {
            var c = Fdm1dMesher.Concentrating(0.0, 10.0, 51, 4.0, 1e6, false);
            var u = Fdm1dMesher.Uniform(0.0, 10.0, 51);
            // sinh(x) = x + x^3/6: with density 1e6 (d = 1e7) the relative departure from the straight line is ~1e-14.
            for (int i = 0; i < 51; i++) Assert.Equal(u.Locations[i], c.Locations[i], 5);
        }

        [Fact]
        public void ValidatesArguments()
        {
            Assert.Throws<ArgumentException>(() => Fdm1dMesher.Uniform(1.0, 1.0, 10));
            Assert.Throws<ArgumentException>(() => Fdm1dMesher.Uniform(2.0, 1.0, 10));
            Assert.Throws<ArgumentException>(() => Fdm1dMesher.Uniform(double.NaN, 1.0, 10));
            Assert.Throws<ArgumentOutOfRangeException>(() => Fdm1dMesher.Uniform(0.0, 1.0, 1));
            Assert.Throws<ArgumentException>(() => Fdm1dMesher.Concentrating(0.0, 1.0, 10, -0.1, 0.1, true));
            Assert.Throws<ArgumentException>(() => Fdm1dMesher.Concentrating(0.0, 1.0, 10, 1.1, 0.1, true));
            Assert.Throws<ArgumentException>(() => Fdm1dMesher.Concentrating(0.0, 1.0, 10, double.NaN, 0.1, true));
            Assert.Throws<ArgumentOutOfRangeException>(() => Fdm1dMesher.Concentrating(0.0, 1.0, 10, 0.5, 0.0, true));
            Assert.Throws<ArgumentOutOfRangeException>(() => Fdm1dMesher.Concentrating(0.0, 1.0, 10, 0.5, -1.0, true));
            Assert.Throws<ArgumentOutOfRangeException>(() => Fdm1dMesher.Concentrating(0.0, 1.0, 10, 0.5, double.PositiveInfinity, true));
            Assert.Throws<ArgumentOutOfRangeException>(() => Fdm1dMesher.Concentrating(0.0, 1.0, 2, 0.5, 0.1, true));
            // two nodes without a required interior point are fine: just the end points
            Assert.Equal(new[] { 0.0, 1.0 }, Fdm1dMesher.Concentrating(0.0, 1.0, 2, 0.5, 0.1, false).Locations.ToArray());
        }
    }
}
