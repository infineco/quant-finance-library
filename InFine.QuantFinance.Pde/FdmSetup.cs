using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Pde
{
    /// <summary>Grid bounds, forward, payoffs and event bookkeeping shared by the engines.</summary>
    internal static class FdmSetup
    {
        /// <summary>
        /// Forward of the stock to <paramref name="maturity"/> in the spot-dividend model: the deterministic path
        /// <c>dS = (r - q) S dt</c> with the jump <c>S -&gt; S (1 - y) - D</c> at each dividend.
        /// </summary>
        public static double Forward(PdeMarket market, double maturity)
        {
            var s = market.Spot;
            var t = 0.0;
            foreach (var dividend in InsideDividends(market, maturity))
            {
                s *= Math.Exp(market.Rate.Integral(t, dividend.Time) - market.DividendYield.Integral(t, dividend.Time));
                s = s * (1.0 - dividend.Proportion) - dividend.Cash;
                t = dividend.Time;
            }
            s *= Math.Exp(market.Rate.Integral(t, maturity) - market.DividendYield.Integral(t, maturity));
            return s > 0.0 ? s : market.Spot;
        }

        /// <summary>Dividends strictly between time 0 and the maturity (by more than 1e-9 of it).</summary>
        public static List<Dividend> InsideDividends(PdeMarket market, double maturity)
        {
            var tolerance = 1e-9 * maturity;
            var list = new List<Dividend>();
            foreach (var d in market.Dividends)
            {
                if (d.Time > tolerance && d.Time < maturity - tolerance) list.Add(d);
            }
            return list;
        }

        /// <summary>
        /// Default log-spot domain, see <see cref="PdeOptions.StandardDeviations"/>: <c>[ln F - W, ln F + W]</c> widened to keep
        /// the spot inside, then replaced at an end by a user bound.
        /// </summary>
        public static void Bounds(PdeMarket market, PdeOptions options, double maturity, double strike, out double lo, out double hi)
        {
            var x0 = Math.Log(market.Spot);
            var centre = Math.Log(Forward(market, maturity));
            var sigma = ReferenceVolatility(market, maturity, strike);
            var width = Math.Max(options.StandardDeviations * sigma * Math.Sqrt(maturity), 0.05);
            lo = Math.Min(centre - width, x0 - 0.5 * width);
            hi = Math.Max(centre + width, x0 + 0.5 * width);
            if (!double.IsNaN(options.MinSpot)) lo = Math.Log(options.MinSpot);
            if (!double.IsNaN(options.MaxSpot)) hi = Math.Log(options.MaxSpot);
            if (!(lo < x0 && x0 < hi))
                throw new ArgumentException("The spot lies outside the spatial domain; adjust PdeOptions.MinSpot and MaxSpot.");
        }

        /// <summary>
        /// Root-mean-square volatility along time at the spot and at the strike, the larger of the two, from eight
        /// mid-interval samples (the width of the default domain, not a pricing input).
        /// </summary>
        public static double ReferenceVolatility(PdeMarket market, double maturity, double strike)
        {
            var best = 0.0;
            for (var p = 0; p < 2; p++)
            {
                var level = p == 0 ? market.Spot : strike;
                if (!(level > 0.0) || !double.IsFinite(level)) continue;
                var sum = 0.0;
                for (var k = 0; k < 8; k++)
                {
                    var sigma = market.Volatility(maturity * (k + 0.5) / 8.0, level);
                    if (!(sigma >= 0.0) || double.IsInfinity(sigma))
                        throw new InvalidOperationException($"The volatility function returned {sigma}; it must be finite and non-negative.");
                    sum += sigma * sigma;
                }
                best = Math.Max(best, Math.Sqrt(sum / 8.0));
            }
            return best;
        }

        /// <summary>The concentration points: the strike (required, if inside the domain) and the spot.</summary>
        public static List<GridPoint> Pins(double spot, double strike, double lo, double hi, params double[] required)
        {
            var points = new List<GridPoint>();
            var lnK = Math.Log(strike);
            var tolerance = 1e-9 * (hi - lo);
            var covered = false;
            foreach (var r in required)
            {
                points.Add(new GridPoint(r, true));
                if (Math.Abs(r - lnK) < tolerance) covered = true;
            }
            if (!covered && lnK > lo && lnK < hi) points.Add(new GridPoint(lnK, true));
            points.Add(new GridPoint(Math.Log(spot), false));
            return points;
        }

        /// <summary>Payoff <c>max(sign (S - K), 0)</c> at the nodes.</summary>
        public static double[] Payoff(PdeGrid grid, int sign, double strike)
        {
            var values = new double[grid.Size];
            for (var i = 0; i < values.Length; i++) values[i] = Math.Max(sign * (grid.S[i] - strike), 0.0);
            return values;
        }

        /// <summary>The conditions holding the dividends that fall inside <c>(0, T)</c> on the levels of <paramref name="times"/>.</summary>
        public static LevelConditions Conditions(PdeMarket market, TimeGrid times, double maturity, bool dirichletLower, bool dirichletUpper)
        {
            var conditions = new LevelConditions { DirichletLower = dirichletLower, DirichletUpper = dirichletUpper };
            foreach (var d in InsideDividends(market, maturity))
            {
                conditions.Dividends.Add(d);
                conditions.DividendLevels.Add(times.LevelOf(d.Time));
            }
            return conditions;
        }

        /// <summary>Index of the node nearest to <paramref name="logSpot"/>.</summary>
        public static int NearestNode(PdeGrid grid, double logSpot)
        {
            var best = 0;
            var distance = double.PositiveInfinity;
            for (var i = 0; i < grid.Size; i++)
            {
                var d = Math.Abs(grid.X[i] - logSpot);
                if (d < distance)
                {
                    distance = d;
                    best = i;
                }
            }
            return best;
        }

        public static IEnumerable<double> DividendTimes(PdeMarket market, double maturity)
        {
            foreach (var d in InsideDividends(market, maturity)) yield return d.Time;
        }

        public static void RequireProduct(double strike, double maturity)
        {
            if (!(strike > 0.0) || !double.IsFinite(strike))
                throw new ArgumentOutOfRangeException(nameof(strike), strike, "The strike must be positive and finite.");
            if (!(maturity > 0.0) || !double.IsFinite(maturity))
                throw new ArgumentOutOfRangeException(nameof(maturity), maturity, "The maturity must be positive and finite.");
        }
    }
}
