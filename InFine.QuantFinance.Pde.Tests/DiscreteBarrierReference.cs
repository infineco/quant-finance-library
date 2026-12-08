using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// Independent reference for a discretely monitored single-barrier option under Black-Scholes, optionally with cash
    /// dividends: backward induction on a fine uniform grid in log-spot with the exact lognormal transition density (a
    /// trapezoid-rule convolution), so there is no time discretisation error and nothing shared with the PDE engine. The
    /// barrier lies half-way between two nodes, which makes the trapezoid rule exact for the jump at the barrier (a step
    /// half-way across a cell integrates to the average of the two nodal values); what remains is the O(h^2) error of the
    /// rule at the strike kink and of the Gaussian window, about 1e-6 for the step used by the tests. A dividend moves the
    /// value function by linear interpolation of the nodal values (O(h^2)), taking each side of the barrier on its own so
    /// that the jump is not smeared.
    /// <para>
    /// Order of events at one date, as in forward time: the stock goes ex-dividend, then the barrier is monitored on the
    /// ex-dividend price. Backward: knock-out on the value after the date, then the dividend shift.
    /// </para>
    /// </summary>
    internal static class DiscreteBarrierReference
    {
        /// <summary>
        /// Value at <paramref name="spot"/> of a claim paying <c>payoff(S_T)</c> at maturity (the last monitoring time), with a
        /// knock-out at every monitoring time: on a hit it pays <paramref name="rebate"/> at that time. Dividends are
        /// <c>(time, cash)</c> with times in (0, maturity); a dividend date that equals a monitoring date is a single event.
        /// </summary>
        public static double KnockOut(Func<double, double> payoff, bool isUp, double spot, double barrier, double rebate,
            double[] monitoringTimes, double rate, double dividendYield, double sigma,
            IReadOnlyList<(double Time, double Cash)>? dividends = null, double step = 0.001)
        {
            var lnH = Math.Log(barrier);
            var maturity = monitoringTimes[monitoringTimes.Length - 1];
            var reach = 9.0 * sigma * Math.Sqrt(maturity);
            var lowest = Math.Min(Math.Log(spot), lnH) - reach;
            var highest = Math.Max(Math.Log(spot), lnH) + reach;
            // node j sits at lnH + (j + 0.5) * step, so lnH is half-way between nodes -1 and 0
            var jMin = (int)Math.Floor((lowest - lnH) / step);
            var jMax = (int)Math.Ceiling((highest - lnH) / step);
            var n = jMax - jMin + 1;
            var x = new double[n];
            for (var i = 0; i < n; i++) x[i] = lnH + (jMin + i + 0.5) * step;
            var barrierCell = -jMin - 1; // index of the node just below the barrier

            bool Hit(double logSpot) => isUp ? logSpot > lnH : logSpot < lnH;

            // events sorted by time: (time, monitored, cash)
            var events = new List<(double Time, bool Monitor, double Cash)>();
            foreach (var t in monitoringTimes) events.Add((t, true, 0.0));
            if (dividends != null)
            {
                foreach (var d in dividends)
                {
                    var index = events.FindIndex(e => e.Time == d.Time);
                    if (index >= 0) events[index] = (events[index].Time, events[index].Monitor, events[index].Cash + d.Cash);
                    else events.Add((d.Time, false, d.Cash));
                }
            }
            events.Sort((a, b) => a.Time.CompareTo(b.Time));

            double[] Knock(double[] values, bool monitor)
            {
                if (!monitor) return values;
                var knocked = new double[n];
                for (var i = 0; i < n; i++) knocked[i] = Hit(x[i]) ? rebate : values[i];
                return knocked;
            }

            double[] Shift(double[] values, double cash)
            {
                if (cash == 0.0) return values;
                var shifted = new double[n];
                for (var i = 0; i < n; i++)
                {
                    var after = Math.Exp(x[i]) - cash;
                    shifted[i] = after <= 0.0 ? values[0] : Interpolate(x, values, Math.Log(after), step, barrierCell);
                }
                return shifted;
            }

            // value after the last event (maturity): payoff, knocked
            var next = new double[n];
            for (var i = 0; i < n; i++) next[i] = payoff(Math.Exp(x[i]));
            next = Knock(next, events[events.Count - 1].Monitor);
            var drift = rate - dividendYield - 0.5 * sigma * sigma;
            for (var e = events.Count - 1; e >= 0; e--)
            {
                var from = e == 0 ? 0.0 : events[e - 1].Time;
                var dt = events[e].Time - from;
                var s = sigma * Math.Sqrt(dt);
                var discount = Math.Exp(-rate * dt);
                if (e == 0) return discount * ConvolveFrom(x, next, Math.Log(spot), drift * dt, s, step);
                var window = (int)Math.Ceiling(8.0 * s / step);
                var current = new double[n];
                for (var i = 0; i < n; i++) current[i] = discount * ConvolveAt(x, next, i, drift * dt, s, step, window);
                // the date events[e - 1]: knock-out on the value after it, then the dividend shift
                next = Shift(Knock(current, events[e - 1].Monitor), events[e - 1].Cash);
            }
            throw new InvalidOperationException("No event.");
        }

        private static double Interpolate(double[] x, double[] values, double at, double step, int barrierCell)
        {
            var position = (at - x[0]) / step;
            var j = (int)Math.Floor(position);
            if (j < 0) return values[0];
            if (j >= x.Length - 1) return values[x.Length - 1];
            var w = position - j;
            if (j == barrierCell)
            {
                // the cell holds the jump: extend each side's own data across it
                var barrierX = 0.5 * (x[j] + x[j + 1]);
                if (at < barrierX)
                {
                    var slope = j > 0 ? (values[j] - values[j - 1]) / step : 0.0;
                    return values[j] + slope * (at - x[j]);
                }
                var upper = j + 2 < x.Length ? (values[j + 2] - values[j + 1]) / step : 0.0;
                return values[j + 1] + upper * (at - x[j + 1]);
            }
            return values[j] * (1.0 - w) + values[j + 1] * w;
        }

        private static double ConvolveAt(double[] x, double[] values, int i, double shift, double s, double step, int window)
        {
            // y_j near x_i + shift: nodes are uniform, so the index of the centre is i + shift / step
            var centre = i + (int)Math.Round(shift / step);
            var lo = Math.Max(0, centre - window);
            var hi = Math.Min(x.Length - 1, centre + window);
            var sum = 0.0;
            var norm = 1.0 / (s * Math.Sqrt(2.0 * Math.PI));
            for (var j = lo; j <= hi; j++)
            {
                var z = (x[j] - x[i] - shift) / s;
                sum += Math.Exp(-0.5 * z * z) * values[j];
            }
            return sum * norm * step;
        }

        private static double ConvolveFrom(double[] x, double[] values, double from, double shift, double s, double step)
        {
            var sum = 0.0;
            var norm = 1.0 / (s * Math.Sqrt(2.0 * Math.PI));
            for (var j = 0; j < x.Length; j++)
            {
                var z = (x[j] - from - shift) / s;
                if (Math.Abs(z) > 9.0) continue;
                sum += Math.Exp(-0.5 * z * z) * values[j];
            }
            return sum * norm * step;
        }
    }
}
