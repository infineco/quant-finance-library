using System;
using System.Collections.Generic;
using System.Diagnostics;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.LongstaffSchwartz;
using InFine.QuantFinance.Models.Concepts;
using InFine.QuantFinance.Pde;

// Sample 7: finite-difference pricing and its references. (1) American and Bermudan puts by the 1D Black-Scholes PDE against a
// Cox-Ross-Rubinstein tree; (2) barrier options against the Reiner-Rubinstein closed form (continuous) and the Broadie-Glasserman-Kou
// correction (discrete); (3) discrete dividends; (4) Heston by ADI against the COS price, and an American Heston put; (5) a Bermudan
// call on the maximum of two assets by multi-factor Longstaff-Schwartz. Nothing here loads a Hybridizer type, so it runs on any host.
// The market data are illustrative, not market levels.

var clock = Stopwatch.StartNew();
const double spot = 100.0, rate = 0.05, vol = 0.25, maturity = 1.0;

// ---- 1. American and Bermudan puts against a binomial tree. ----
Console.WriteLine("== Puts on S = 100, T = 1y, r = 5%, q = 0, vol = 25% (PDE 200 steps x 400 nodes; CRR tree 4000 steps) ==");
Console.WriteLine();
var vanilla = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(spot, rate, 0.0, vol), new PdeOptions { TimeSteps = 200, SpaceNodes = 400 });
double[] quarterly = { 0.25, 0.5, 0.75, 1.0 };
Console.WriteLine($"{"K",5}{"European",12}{"closed form",13}{"Bermudan",11}{"tree",9}{"American",11}{"tree",9}{"premium",9}");
foreach (double strike in new[] { 90.0, 100.0, 110.0 })
{
    double european = vanilla.European(OptionType.Put, strike, maturity).Price;
    double closed = BlackScholes.Price(OptionType.Put, spot, strike, maturity, rate, 0.0, vol);
    double bermudan = vanilla.Bermudan(OptionType.Put, strike, maturity, quarterly).Price;
    double bermudanTree = Binomial(strike, 4000, exerciseEvery: 1000);
    double american = vanilla.American(OptionType.Put, strike, maturity).Price;
    double americanTree = Binomial(strike, 4000, exerciseEvery: 1);
    Console.WriteLine($"{strike,5:F0}{european,12:F5}{closed,13:F5}{bermudan,11:F5}{bermudanTree,9:F4}{american,11:F5}{americanTree,9:F4}{american - european,9:F4}");
}
Console.WriteLine($"(the tree is itself within about 1e-3 of the limit: its European price at K = 100 is {Binomial(100.0, 4000, exerciseEvery: 0):F4} against {BlackScholes.Price(OptionType.Put, spot, 100.0, maturity, rate, 0.0, vol):F4})");

Console.WriteLine();
Console.WriteLine("American put K = 100 against the number of time steps (the projection makes it first order in time)");
Console.WriteLine($"{"steps",7}{"nodes",7}{"price",11}{"error vs tree",15}");
double reference = Binomial(100.0, 4000, exerciseEvery: 1);
foreach (int steps in new[] { 25, 50, 100, 200, 400 })
{
    var engine = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(spot, rate, 0.0, vol), new PdeOptions { TimeSteps = steps, SpaceNodes = 400 });
    double price = engine.American(OptionType.Put, 100.0, maturity).Price;
    Console.WriteLine($"{steps,7}{400,7}{price,11:F5}{price - reference,15:E2}");
}

// ---- 2. Barrier options. ----
Console.WriteLine();
Console.WriteLine("== Barrier options, T = 1y, K = 100, vol 25%: PDE against the Reiner-Rubinstein closed form ==");
Console.WriteLine();
var barrierEngine = new FdBlackScholesBarrierEngine(PdeMarket.BlackScholes(spot, rate, 0.0, vol), new PdeOptions { TimeSteps = 200, SpaceNodes = 400 });
var barriers = new (string Name, OptionType Type, BarrierType Kind, double Barrier)[]
{
    ("up-and-out call, B = 130", OptionType.Call, BarrierType.UpOut, 130.0),
    ("up-and-in call, B = 130", OptionType.Call, BarrierType.UpIn, 130.0),
    ("down-and-out put, B = 80", OptionType.Put, BarrierType.DownOut, 80.0),
    ("down-and-in put, B = 85", OptionType.Put, BarrierType.DownIn, 85.0),
};
Console.WriteLine($"{"Option",-26}{"PDE",10}{"closed form",13}{"error",11}");
foreach (var (name, type, kind, barrier) in barriers)
{
    double pde = barrierEngine.Price(type, 100.0, kind, barrier, 0.0, maturity).Price;
    double closed = BarrierPrice(type, kind, barrier, maturity, vol);
    Console.WriteLine($"{name,-26}{pde,10:F5}{closed,13:F5}{pde - closed,11:E2}");
}
Console.WriteLine();
Console.WriteLine("Discrete monitoring, 52 weekly dates: the PDE knocks out on the dates; the continuous formula with the barrier moved away by");
Console.WriteLine("exp(0.5826 vol sqrt(dt)) (Broadie, Glasserman and Kou) is an approximation of it, and the continuous price is a lower bound for a knock-out");
double[] weekly = new double[52];
for (int i = 0; i < weekly.Length; i++) weekly[i] = (i + 1) / 52.0;
double shift = Math.Exp(0.5826 * vol * Math.Sqrt(1.0 / 52.0));
Console.WriteLine($"{"Option",-26}{"discrete PDE",14}{"BGK",10}{"continuous",12}");
foreach (var (name, type, kind, barrier) in new[] { barriers[0], barriers[2] })
{
    double discrete = barrierEngine.Price(type, 100.0, kind, barrier, 0.0, maturity, weekly).Price;
    double bgk = BarrierPrice(type, kind, kind == BarrierType.UpOut ? barrier * shift : barrier / shift, maturity, vol);
    double continuous = BarrierPrice(type, kind, barrier, maturity, vol);
    Console.WriteLine($"{name,-26}{discrete,14:F5}{bgk,10:F5}{continuous,12:F5}");
}

// ---- 3. Discrete dividends. ----
Console.WriteLine();
Console.WriteLine("== Discrete dividends, T = 1y, K = 100, vol 25% (the stock falls from S to S (1 - y) - D on the ex-date) ==");
Console.WriteLine();
double proportional = 0.04;
var withProportional = new FdBlackScholesVanillaEngine(
    PdeMarket.BlackScholes(spot, rate, 0.0, vol, new[] { new Dividend(0.5, 0.0, proportional) }), new PdeOptions { TimeSteps = 200, SpaceNodes = 400 });
double pdeCall = withProportional.European(OptionType.Call, 100.0, maturity).Price;
double exactCall = BlackScholes.Price(OptionType.Call, spot * (1.0 - proportional), 100.0, maturity, rate, 0.0, vol);
Console.WriteLine($"4% proportional dividend at 6M, European call: PDE {pdeCall:F5}, exact Black-Scholes on S (1 - y) {exactCall:F5}, error {pdeCall - exactCall:E2}");
double cash = 3.0, exDate = 0.4;
var withCash = new FdBlackScholesVanillaEngine(
    PdeMarket.BlackScholes(spot, rate, 0.0, vol, new[] { new Dividend(exDate, cash) }), new PdeOptions { TimeSteps = 200, SpaceNodes = 400 });
double escrowedSpot = spot - cash * Math.Exp(-rate * exDate);
Console.WriteLine();
Console.WriteLine($"Cash dividend of {cash:F0} at {exDate} years: the PDE (volatility on the quoted stock) next to Black-Scholes on the escrowed spot {escrowedSpot:F4}");
Console.WriteLine("(two different models, so the gap is not an error; American put and call by PDE only)");
Console.WriteLine($"{"",-12}{"PDE",10}{"escrowed BS",13}{"no dividend",13}");
Console.WriteLine($"{"European call",-12}{withCash.European(OptionType.Call, 100.0, maturity).Price,10:F5}{BlackScholes.Price(OptionType.Call, escrowedSpot, 100.0, maturity, rate, 0.0, vol),13:F5}{vanilla.European(OptionType.Call, 100.0, maturity).Price,13:F5}");
Console.WriteLine($"{"European put",-12}{withCash.European(OptionType.Put, 100.0, maturity).Price,10:F5}{BlackScholes.Price(OptionType.Put, escrowedSpot, 100.0, maturity, rate, 0.0, vol),13:F5}{vanilla.European(OptionType.Put, 100.0, maturity).Price,13:F5}");
Console.WriteLine($"{"American call",-12}{withCash.American(OptionType.Call, 100.0, maturity).Price,10:F5}{"",13}{vanilla.American(OptionType.Call, 100.0, maturity).Price,13:F5}");
Console.WriteLine($"{"American put",-12}{withCash.American(OptionType.Put, 100.0, maturity).Price,10:F5}{"",13}{vanilla.American(OptionType.Put, 100.0, maturity).Price,13:F5}");

// ---- 4. Heston by ADI. ----
Console.WriteLine();
var heston = new HestonParameters(V0: 0.04, Kappa: 2.0, Theta: 0.04, Xi: 0.3, Rho: -0.7);
Console.WriteLine($"== Heston (v0 {heston.V0}, kappa {heston.Kappa}, theta {heston.Theta}, xi {heston.Xi}, rho {heston.Rho}; Feller ratio {heston.FellerRatio:F2}), T = 1y, S = 100, r = 5%, q = 0 ==");
Console.WriteLine();
var hestonEngine = new FdHestonVanillaEngine(spot, heston, rate, 0.0, new FdHestonOptions { TimeSteps = 100, SpaceNodes = 200, VarianceNodes = 60 });
double forward = spot * Math.Exp(rate * maturity), discount = Math.Exp(-rate * maturity);
Console.WriteLine("European, modified Craig-Sneyd ADI on 100 steps x 200 x 60 nodes against the COS price (4096 terms)");
Console.WriteLine($"{"K",5}{"type",6}{"COS",11}{"ADI",11}{"error",11}{"delta",9}{"vega",9}");
foreach (var (type, strike) in new[] { (OptionType.Put, 90.0), (OptionType.Put, 100.0), (OptionType.Call, 100.0), (OptionType.Call, 110.0) })
{
    double cos = Heston.Price(type, forward, strike, discount, maturity, heston);
    HestonPdeResult adi = hestonEngine.European(type, strike, maturity);
    Console.WriteLine($"{strike,5:F0}{(type == OptionType.Put ? "put" : "call"),6}{cos,11:F5}{adi.Price,11:F5}{adi.Price - cos,11:E2}{adi.Delta,9:F4}{adi.Vega,9:F3}");
}
Console.WriteLine();
Console.WriteLine("American put (projection on the whole grid after every step) against the European one");
Console.WriteLine($"{"K",5}{"European",11}{"American",11}{"premium",10}");
foreach (double strike in new[] { 90.0, 100.0, 110.0 })
{
    double european = hestonEngine.European(OptionType.Put, strike, maturity).Price;
    double american = hestonEngine.American(OptionType.Put, strike, maturity).Price;
    Console.WriteLine($"{strike,5:F0}{european,11:F5}{american,11:F5}{american - european,10:F5}");
}

// ---- 5. Two-asset Bermudan max call by multi-factor Longstaff-Schwartz. ----
Console.WriteLine();
Console.WriteLine("== Bermudan call on the maximum of two assets: K = 100, T = 3y, 9 exercise dates, r = 5%, q = 10%, vol 20%, independent ==");
Console.WriteLine("   (Broadie-Glasserman 2004 and Andersen-Broadie 2004; cubic basis plus the exercise value; the exercise rule is fitted on 200,000 paths and");
Console.WriteLine("   priced on 200,000 independent ones, which makes the estimate low-biased: the standard error covers the sampling only)");
Console.WriteLine();
double[] times = new double[10];
for (int i = 0; i < times.Length; i++) times[i] = 3.0 * i / 9.0;
var independent = CholeskyCorrelation.Independent(2);
Console.WriteLine($"{"S0",5}{"reference",11}{"LS price",10}{"std error",11}{"price - ref",13}");
double[] references = { 8.08, 13.90, 21.34 };
double[] starts = { 90.0, 100.0, 110.0 };
for (int i = 0; i < starts.Length; i++)
{
    double[] spots = { starts[i], starts[i] }, vols = { 0.2, 0.2 }, yields = { 0.1, 0.1 };
    var solver = new MultiFactorLongstaffSchwartz(new MaxCallCashFlow(100.0, 2), MultiFactorLongstaffSchwartz.FlatDiscountFactors(0.05, times), null, 3, true);
    var train = MultiAssetPaths.SimulateBlackScholes(spots, vols, yields, 0.05, independent, times, 200_000, new Normals(31 + i).Fill);
    var fresh = MultiAssetPaths.SimulateBlackScholes(spots, vols, yields, 0.05, independent, times, 200_000, new Normals(131 + i).Fill);
    LongstaffSchwartzResult result = solver.Value(solver.Train(train), fresh);
    Console.WriteLine($"{starts[i],5:F0}{references[i],11:F2}{result.Price,10:F3}{result.StandardError,11:F3}{result.Price - references[i],13:F3}");
}

Console.Error.WriteLine($"Elapsed {clock.Elapsed.TotalSeconds:F1} s");

// Reiner-Rubinstein closed form of a single-barrier option with no rebate, K = 100.
double BarrierPrice(OptionType type, BarrierType kind, double barrier, double expiry, double sigma) =>
    BarrierKernels.Price((int)type, kind == BarrierType.UpIn || kind == BarrierType.UpOut, kind == BarrierType.UpIn || kind == BarrierType.DownIn,
        spot, 100.0, barrier, 0.0, expiry, rate, 0.0, sigma);

// Cox-Ross-Rubinstein tree for a put on `spot` with the sample's rate, volatility and no dividend. exerciseEvery = 1 is American, 0 is European,
// n > 1 allows exercise every n steps (and at maturity).
double Binomial(double strike, int steps, int exerciseEvery)
{
    double dt = maturity / steps, up = Math.Exp(vol * Math.Sqrt(dt)), down = 1.0 / up;
    double p = (Math.Exp(rate * dt) - down) / (up - down), df = Math.Exp(-rate * dt);
    var value = new double[steps + 1];
    for (int j = 0; j <= steps; j++) value[j] = Math.Max(strike - spot * Math.Pow(up, 2 * j - steps), 0.0);
    for (int n = steps - 1; n >= 0; n--)
    {
        bool exercise = exerciseEvery > 0 && n % exerciseEvery == 0 && n > 0;
        for (int j = 0; j <= n; j++)
        {
            double continuation = df * (p * value[j + 1] + (1.0 - p) * value[j]);
            value[j] = exercise ? Math.Max(continuation, strike - spot * Math.Pow(up, 2 * j - n)) : continuation;
        }
    }
    return value[0];
}

// Standard normals from System.Random (Marsaglia polar method); the seed makes every run identical.
sealed class Normals
{
    private readonly Random _random;
    private double _spare;
    private bool _hasSpare;

    public Normals(int seed) { _random = new Random(seed); }

    public void Fill(double[] destination)
    {
        for (int i = 0; i < destination.Length; i++) destination[i] = Next();
    }

    private double Next()
    {
        if (_hasSpare) { _hasSpare = false; return _spare; }
        double u, v, q;
        do
        {
            u = 2.0 * _random.NextDouble() - 1.0;
            v = 2.0 * _random.NextDouble() - 1.0;
            q = u * u + v * v;
        } while (q >= 1.0 || q == 0.0);
        double f = Math.Sqrt(-2.0 * Math.Log(q) / q);
        _spare = v * f;
        _hasSpare = true;
        return u * f;
    }
}
