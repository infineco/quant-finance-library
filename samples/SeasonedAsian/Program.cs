using System;
using InFine.QuantFinance.Payoffs.Equity;

// The previous fixing was 90 and today's published fixing is 110.
const double knownSum = 90 + 110;
const int knownCount = 2;
const double strike = 100;
int[] future = { 1, 3 };
double[][] paths = { [110, 100, 105, 110], [110, 95, 92, 85] };

double call = 0, put = 0;
foreach (double[] path in paths)
{
    call += SeasonedAsianMath.PathPayoff(path, future, knownSum, knownCount, strike, 1);
    put += SeasonedAsianMath.PathPayoff(path, future, knownSum, knownCount, strike, -1);
}

// Two equally likely scenarios, paid in six months at a flat 4% continuously compounded rate.
double discount = Math.Exp(-0.04 * 0.5);
Console.WriteLine($"Call {discount * call / paths.Length:F6}, put {discount * put / paths.Length:F6}");
