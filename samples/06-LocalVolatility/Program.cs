using System;
using System.Collections.Generic;
using System.Linq;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.Pde;
using InFine.QuantFinance.Random;
using InFine.QuantFinance.Random.QuasiRandom;
using InFine.QuantFinance.Volatility;

// Sample 6: Dupire local volatility on a calibrated SSVI surface.
//  1. an SSVI surface is calibrated to synthetic smiles and its local volatility is read next to the implied one;
//  2. European options priced by a finite-difference PDE under that local volatility give back the SSVI implied vols;
//  3. a barrier option is priced by the PDE under the local volatility and under a flat at-the-money volatility;
//  4. a three-year autocallable is priced by Monte Carlo (Sobol, Brownian bridge) under the same two volatilities.
// Everything runs on the host (no Hybridizer type is loaded), so it runs on any machine, Apple Silicon included.

const double spot = 100.0, rate = 0.03, dividendYield = 0.015;
var valuation = new DateOnly(2026, 3, 16);
var forwards = new SpotForwardCurve(spot,
    new FlatForward(valuation, rate, DayCounter.Actual365Fixed),
    new FlatForward(valuation, dividendYield, DayCounter.Actual365Fixed));

// ---------------------------------------------------------------------------------------------------------------------
// 1. Calibrate SSVI and build the local volatility
// ---------------------------------------------------------------------------------------------------------------------
var truth = new SsviParameters(rho: -0.4, eta: 0.9, gamma: 0.4);
double[] pillars = { 0.5, 1.0, 2.0, 3.0 };
double[] truthThetas = { 0.02, 0.045, 0.10, 0.17 };
var noise = new Random(2026);
var smiles = new List<SmileQuotes>();
for (int p = 0; p < pillars.Length; p++)
{
    double forward = forwards.Forward(pillars[p]);
    var strikes = new List<double>();
    var vols = new List<double>();
    for (int i = -7; i <= 7; i++)
    {
        double k = 0.06 * i;
        double w = truth.TotalVariance(k, truthThetas[p]);
        strikes.Add(forward * Math.Exp(k));
        vols.Add(Math.Sqrt(w / pillars[p]) + (noise.NextDouble() - 0.5) * 0.002);
    }
    smiles.Add(new SmileQuotes(pillars[p], forward, strikes, vols));
}

SsviCalibrationResult fit = SsviCalibrator.Calibrate(smiles);
// A monotone cubic ATM total variance gives a local volatility without jumps at the pillars.
var surface = new SsviVolatilitySurface(forwards, fit.Parameters, fit.Maturities, fit.AtTheMoneyTotalVariances,
    SsviThetaInterpolation.MonotoneCubic);
var local = new LocalVolatilitySurface(surface);

Console.WriteLine("== SSVI fit to noisy synthetic smiles (4 expiries, 15 strikes each, +-0.1 vol point of noise) ==");
Console.WriteLine();
Console.WriteLine($"rho {fit.Parameters.Rho:F4} (true {truth.Rho}), eta {fit.Parameters.Eta:F4} (true {truth.Eta}), gamma {fit.Parameters.Gamma:F4} (true {truth.Gamma}); " +
                  $"max |dvol| {fit.MaxAbsoluteVolatilityError:0.00E+0}, converged {fit.Converged}");
Console.WriteLine($"theta {string.Join(" ", fit.AtTheMoneyTotalVariances.Select(t => t.ToString("F4")))} (true {string.Join(" ", truthThetas.Select(t => t.ToString("F4")))})");

Console.WriteLine();
Console.WriteLine("== Implied volatility | Dupire local volatility, % (rows: expiry, columns: K/F) ==");
double[] queryMaturities = { 0.25, 0.5, 1.0, 2.0, 3.0 };
double[] moneyness = { 0.70, 0.85, 1.00, 1.15, 1.30 };
Console.WriteLine();
Console.Write($"{"T",6}");
foreach (double m in moneyness) Console.Write($"{m,16:F2}");
Console.WriteLine();
foreach (double t in queryMaturities)
{
    Console.Write($"{t,6:F2}");
    foreach (double m in moneyness)
    {
        double strike = m * forwards.Forward(t);
        Console.Write($"{surface.ImpliedVolatility(t, strike) * 100.0,9:F2} |{local.LocalVolatility(t, strike) * 100.0,5:F1}");
    }
    Console.WriteLine();
}

// ---------------------------------------------------------------------------------------------------------------------
// 2. European options by PDE under the local volatility
// ---------------------------------------------------------------------------------------------------------------------
var pdeOptions = new PdeOptions { TimeSteps = 400, SpaceNodes = 800 };
var localMarket = new PdeMarket(spot, LocalVolatilities.FromSurface(local), new FlatRate(rate), new FlatRate(dividendYield));
var localEngine = new FdBlackScholesVanillaEngine(localMarket, pdeOptions);

Console.WriteLine();
Console.WriteLine("== European options, T = 1y: PDE under the local volatility vs Black-76 at the SSVI implied volatility ==");
Console.WriteLine();
Console.WriteLine($"{"K",7}{"type",6}{"SSVI vol",10}{"Black-76",11}{"PDE",11}{"PDE vol",10}{"error bp",10}");
double maturity = 1.0, discount = Math.Exp(-rate * maturity), forward1 = forwards.Forward(maturity);
foreach (double m in new[] { 0.80, 0.90, 1.00, 1.10, 1.20 })
{
    double strike = Math.Round(m * forward1, 2);
    OptionType type = strike < forward1 ? OptionType.Put : OptionType.Call;
    double impliedVol = surface.ImpliedVolatility(maturity, strike);
    double black = surface.Price(type, maturity, strike, discount);
    double pde = localEngine.European(type, strike, maturity).Price;
    double pdeVol = ImpliedVolatility.Black76(forward1, strike, maturity, discount, pde, type);
    Console.WriteLine($"{strike,7:F2}{(type == OptionType.Put ? "put" : "call"),6}{impliedVol * 100.0,9:F3}%{black,11:F5}{pde,11:F5}{pdeVol * 100.0,9:F3}%{(pdeVol - impliedVol) * 1e4,10:F3}");
}

// ---------------------------------------------------------------------------------------------------------------------
// 3. Barrier options by PDE: local volatility vs flat at-the-money volatility
// ---------------------------------------------------------------------------------------------------------------------
double flatVol1 = surface.ImpliedVolatility(maturity, forward1);
var flatEngine = new FdBlackScholesBarrierEngine(PdeMarket.BlackScholes(spot, rate, dividendYield, flatVol1), pdeOptions);
var localBarrier = new FdBlackScholesBarrierEngine(localMarket, pdeOptions);

Console.WriteLine();
Console.WriteLine($"== Barrier options, T = 1y, K = 100, continuous monitoring: PDE under local volatility vs flat {flatVol1 * 100.0:F2}% (the 1y at-the-money implied volatility) ==");
Console.WriteLine();
Console.WriteLine($"{"Option",-26}{"local vol",11}{"flat vol",11}{"flat closed form",18}{"local - flat",14}");
BarrierRow("up-and-out call, B = 130", OptionType.Call, BarrierType.UpOut, 130.0);
BarrierRow("down-and-out put, B = 80", OptionType.Put, BarrierType.DownOut, 80.0);
BarrierRow("down-and-in put, B = 85", OptionType.Put, BarrierType.DownIn, 85.0);

void BarrierRow(string name, OptionType type, BarrierType barrierType, double barrier)
{
    double withLocal = localBarrier.Price(type, 100.0, barrierType, barrier, 0.0, maturity).Price;
    double withFlat = flatEngine.Price(type, 100.0, barrierType, barrier, 0.0, maturity).Price;
    bool isUp = barrierType == BarrierType.UpIn || barrierType == BarrierType.UpOut;
    bool isIn = barrierType == BarrierType.DownIn || barrierType == BarrierType.UpIn;
    double closedForm = BarrierKernels.Price((int)type, isUp, isIn, spot, 100.0, barrier, 0.0, maturity, rate, dividendYield, flatVol1);
    Console.WriteLine($"{name,-26}{withLocal,11:F4}{withFlat,11:F4}{closedForm,18:F4}{withLocal - withFlat,14:F4}");
}

// ---------------------------------------------------------------------------------------------------------------------
// 4. Autocallable by Monte Carlo: local volatility vs flat at-the-money volatility
// ---------------------------------------------------------------------------------------------------------------------
// Observations at 1, 2 and 3 years: the note is called, with its coupon, the first time the index is at or above its start
// level; at maturity it repays the notional if the index is above 60% of the start level and the index performance below that.
// Paths: scrambled Sobol with Brownian bridge on 216 steps graded from a fine step at the short end (the local volatility of a
// smile blows up as the expiry shrinks), 16 independent replications of 2^13 paths. The first-order weak error of the Euler
// scheme is removed by the Richardson combination 2 P_fine - P_coarse (the coarse grid keeps every other pillar and reuses the
// same Brownian path). The standard error is the spread of the 16 replication means.
const double coupon = 0.07, protection = 0.60;
double[] edges = { 0.0, 0.5, 1.0, 2.0, 3.0 };
int[] gaps = { 96, 48, 48, 24 };
double[] times = GradedTimes(edges, gaps);
int[] observation = { 144, 192, 216 };   // pillar indices of t = 1, 2, 3 on the fine grid

double flatVol3 = surface.ImpliedVolatility(3.0, forwards.Forward(3.0));
var flatSurface = new FlatSurface(forwards, flatVol3);
var estimator = new Estimator(times);

Console.WriteLine();
Console.WriteLine($"== Monte Carlo (Sobol + Brownian bridge, Richardson over 216 and 108 steps): local volatility vs flat {flatVol3 * 100.0:F2}% (the 3y at-the-money implied volatility) ==");
Console.WriteLine();
Console.WriteLine($"{"Product",-34}{"local vol",20}{"flat vol",20}");

Func<double[], int, double> europeanCall = (path, d) => Math.Max(path[192 / d] - forwards.Forward(2.0), 0.0);   // T = 2y, at the forward
Func<double[], int, double> autocallable = (path, d) => AutocallPresentValue(path, d);

(double mean, double standardError)[] withLocal = estimator.Run(local, new[] { europeanCall, autocallable });
(double mean, double standardError)[] withFlat = estimator.Run(new LocalVolatilitySurface(flatSurface), new[] { europeanCall, autocallable });

double forward2 = forwards.Forward(2.0), discount2 = Math.Exp(-rate * 2.0);
double impliedFromMonteCarlo = ImpliedVolatility.Black76(forward2, forward2, 2.0, 1.0, withLocal[0].mean, OptionType.Call);
double impliedFromSurface = surface.ImpliedVolatility(2.0, forward2);
Console.WriteLine($"{"2y call at the forward (undisc.)",-34}{withLocal[0].mean,12:F4} +/-{withLocal[0].standardError,5:F4}{withFlat[0].mean,12:F4} +/-{withFlat[0].standardError,5:F4}");
Console.WriteLine($"{"3y autocallable, PV per 100",-34}{withLocal[1].mean,12:F4} +/-{withLocal[1].standardError,5:F4}{withFlat[1].mean,12:F4} +/-{withFlat[1].standardError,5:F4}");
Console.WriteLine();
Console.WriteLine($"Check: the local-volatility Monte Carlo prices the 2y at-the-money call at implied vol {impliedFromMonteCarlo * 100.0:F2}%, the SSVI surface says {impliedFromSurface * 100.0:F2}%");
Console.WriteLine($"       the flat-volatility Monte Carlo gives {withFlat[0].mean:F4} against Black {Black76.Price(OptionType.Call, forward2, forward2, 1.0, 2.0, flatVol3):F4}");

double AutocallPresentValue(double[] path, int divisor)
{
    double start = path[0];
    for (int o = 0; o < observation.Length; o++)
    {
        double level = path[observation[o] / divisor] / start;
        double t = times[observation[o]];
        if (level >= 1.0)
            return 100.0 * (1.0 + coupon * (o + 1)) * Math.Exp(-rate * t);
        if (o == observation.Length - 1)
            return 100.0 * (level >= protection ? 1.0 : level) * Math.Exp(-rate * t);
    }
    return 0.0;
}

static double[] GradedTimes(double[] edges, int[] gaps)
{
    var result = new List<double>();
    for (int g = 0; g < gaps.Length; g++)
        for (int j = 0; j < gaps[g]; j++)
            result.Add(edges[g] + (edges[g + 1] - edges[g]) * j / gaps[g]);
    result.Add(edges[^1]);
    return result.ToArray();
}

/// <summary>w(t, k) = sigma^2 t on a forward curve: the Black-Scholes smile, whose local volatility is sigma everywhere.</summary>
sealed class FlatSurface : VolatilitySurface
{
    readonly double _sigma;

    public FlatSurface(IForwardCurve forwards, double sigma) : base(forwards)
    {
        _sigma = sigma;
    }

    public override ITotalVarianceSlice Slice(double t) => new FlatSlice(_sigma * _sigma * t);

    readonly struct FlatSlice : ITotalVarianceSlice
    {
        readonly double _w;

        public FlatSlice(double w)
        {
            _w = w;
        }

        public double TotalVariance(double k) => _w;

        public double TotalVarianceDerivative(double k) => 0.0;

        public double TotalVarianceSecondDerivative(double k) => 0.0;
    }
}

/// <summary>
/// Richardson-extrapolated Monte Carlo of user payoffs under a local volatility: scrambled Sobol with a Brownian bridge on the
/// fine grid, fine and coarse paths driven by the same Brownian motion, replications for the standard error.
/// </summary>
sealed class Estimator
{
    const int Log2Paths = 13, Replications = 16;
    readonly double[] _fine;
    readonly double[] _coarse;

    public Estimator(double[] fineTimes)
    {
        _fine = fineTimes;
        _coarse = LocalVolatilityMonteCarlo.CoarsenTimes(fineTimes);
    }

    /// <summary>
    /// Each payoff gets the path and a divisor (1 on the fine grid, 2 on the coarse one: a fine pillar index divided by it is the
    /// coarse pillar index) and returns the discounted or undiscounted payoff; the result is the mean and standard error of the
    /// Richardson combination <c>2 P_fine - P_coarse</c>.
    /// </summary>
    public (double mean, double standardError)[] Run(LocalVolatilitySurface surface, Func<double[], int, double>[] payoffs)
    {
        var fineSimulator = new LocalVolatilityMonteCarlo(surface, _fine);
        var coarseSimulator = new LocalVolatilityMonteCarlo(surface, _coarse);
        int steps = _fine.Length - 1, paths = 1 << Log2Paths;
        var bridge = new BrownianBridge(new ReadOnlySpan<double>(_fine, 1, steps));
        var z = new double[steps];
        var w = new double[steps];
        var normals = new double[steps];
        var coarseNormals = new double[steps / 2];
        var finePath = new double[steps + 1];
        var coarsePath = new double[steps / 2 + 1];
        var means = new double[payoffs.Length][];
        for (int i = 0; i < means.Length; i++) means[i] = new double[Replications];

        for (int replication = 0; replication < Replications; replication++)
        {
            var sobol = new SobolGenerator(steps, SobolScramblingKind.LinearMatrixAndDigitalShift, 0x51D5EEDUL, (uint)replication, skipZeroPoint: false);
            var sums = new double[payoffs.Length];
            for (int p = 0; p < paths; p++)
            {
                sobol.NextGaussians(z);
                bridge.BuildPath(z, w);
                for (int t = 0; t < steps; t++)
                    normals[t] = (w[t] - (t == 0 ? 0.0 : w[t - 1])) / Math.Sqrt(_fine[t + 1] - _fine[t]);
                fineSimulator.SimulatePath(normals, finePath);
                LocalVolatilityMonteCarlo.CoarsenNormals(_fine, normals, coarseNormals);
                coarseSimulator.SimulatePath(coarseNormals, coarsePath);
                for (int i = 0; i < payoffs.Length; i++)
                    sums[i] += 2.0 * payoffs[i](finePath, 1) - payoffs[i](coarsePath, 2);
            }
            for (int i = 0; i < payoffs.Length; i++) means[i][replication] = sums[i] / paths;
        }

        var result = new (double, double)[payoffs.Length];
        for (int i = 0; i < payoffs.Length; i++)
        {
            double mean = 0.0;
            foreach (double v in means[i]) mean += v;
            mean /= Replications;
            double squares = 0.0;
            foreach (double v in means[i]) squares += (v - mean) * (v - mean);
            result[i] = (mean, Math.Sqrt(squares / (Replications - 1) / Replications));
        }
        return result;
    }
}
