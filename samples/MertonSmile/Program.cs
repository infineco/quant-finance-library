using System;
using InFine.QuantFinance.ClosedForm;

const double spot = 100, t = 0.5, rate = 0.03, yieldRate = 0.01, sigma = 0.16;
var jumps = new MertonJumpParameters(1.7, -0.14, 0.28);
Console.WriteLine("strike,call,implied_volatility,terms,tail_bound");
for (int strike = 60; strike <= 160; strike += 10)
{
    var call = MertonJumpDiffusion.Price(OptionType.Call, spot, strike, t, rate, yieldRate, sigma, jumps);
    if (!call.Converged)
        throw new InvalidOperationException($"Poisson budget exhausted at strike {strike}.");
    double iv = ImpliedVolatility.BlackScholes(spot, strike, t, rate, yieldRate, call.Price, OptionType.Call);
    Console.WriteLine($"{strike},{call.Price:F8},{iv:F8},{call.Terms},{call.TailBound:E3}");
}
