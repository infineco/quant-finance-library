using System;
using System.Linq;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.Payoffs.Equity;
using InFine.QuantFinance.Volatility;

var today = new DateOnly(2026, 1, 15);
var funding = new FlatForward(today, 0.04, DayCounter.Actual365Fixed);
var dividends = new FlatForward(today, 0.015, DayCounter.Actual365Fixed);
var forwards = new SpotForwardCurve(100, funding, dividends);
var flat = new SviRawParameters(0.04, 0, 0, 0, 1);
var skew = new SviRawParameters(0.032, 0.04, -0.45, 0, 0.2);

VarianceSwapReplication Show(string label, SviRawParameters smile, double t, double wing, int intervals)
{
    var surface = new SviVolatilitySurface(forwards, new[] { 1.0 }, new[] { smile });
    double forward = forwards.Forward(t);
    double[] strikes = ArbitrageChecks.Grid(-wing, wing, intervals + 1).Select(k => forward * Math.Exp(k)).ToArray();
    var strip = VarianceSwapReplication.Replicate(surface, t, funding.DiscountFactor(t), strikes);
    Console.WriteLine($"{label,-5} {t,4:F1} {strip.LowerStrike,8:F2} {strip.UpperStrike,8:F2} {strip.MaxLogGap,10:F7} " +
                      $"{strip.Options.Count,6} {strip.FairVariance,12:F9}");
    return strip;
}

Console.WriteLine("Smile    T    Lower    Upper    Max gap   Legs     Variance");
Show("Flat", flat, 0.5, 0.25, 256);
Show("Flat", flat, 0.5, 1, 128);
Show("Flat", flat, 0.5, 1, 1024);
Show("SVI", skew, 1, 2, 2048);
var result = Show("SVI", skew, 1, 2, 4096);

Console.WriteLine($"\nSVI forward {result.Forward:F6}, discount factor {result.DiscountFactor:F6}");
Console.WriteLine("Near the forward");
foreach (var leg in result.Options.Skip(result.Options.Count / 2 - 1).Take(3))
    Console.WriteLine($"{leg.Type,4} K={leg.Strike:F6} units={leg.Quantity:G8} price={leg.Price:F6} variance={leg.Contribution:G8}");
double pv = result.Options.Sum(o => o.Quantity * o.Price);
Console.WriteLine($"Strip PV / discount factor = {pv / result.DiscountFactor:F9}");

Console.WriteLine("\nOne realised path over one year, strike 0.04");
void Observe(double[] path, double cap)
{
    int n = path.Length - 1;
    double rv = VarianceSwapMath.RealisedVariance(path, n, n, 0.04, cap);
    Console.WriteLine($"Steps {n}, cap {cap:F1}, realised {rv:F6}, undiscounted payoff {VarianceSwapMath.Payoff(rv, 0.04):F6}");
}
Observe(new double[] { 100, 100 }, 0);
Observe(new double[] { 100, 130, 100 }, 0);
Observe(new double[] { 100, 130, 100 }, 1.5);
