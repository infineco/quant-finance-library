using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Models.Concepts;
using InFine.QuantFinance.Models.Diffusion;
using InFine.QuantFinance.Payoffs.Equity;
using InFine.QuantFinance.Random.DotNet;
using InFine.QuantFinance.Volatility;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>Models: Heston COS and calibration, Hull-White, Monte Carlo payoffs, Longstaff-Schwartz.</summary>
    internal static class ModelsArea
    {
        public static void Run(AreaArgs args)
        {

            var input = JsonNode.Parse(File.ReadAllText(args.InputsPath))!;
            var output = new JsonObject();
            double[] Arr(JsonNode n) => n.AsArray().Select(x => (double)x!).ToArray();

            // ------------------------------------------------------------ Heston COS
            var hp = new JsonArray(); var h4096 = new JsonObject();
            int idx = 0;
            foreach (var c in input["heston"]!.AsArray())
            {
                var p = Arr(c!["p"]!);
                var par = new HestonParameters(p[0], p[1], p[2], p[3], p[4]);
                double F = (double)c["F"]!, K = (double)c["K"]!, DF = (double)c["DF"]!, T = (double)c["T"]!;
                hp.Add(Heston.Price(OptionType.Call, F, K, DF, T, par));
                if (((string)c["set"]!).StartsWith("P2", StringComparison.Ordinal) && T >= 3) h4096[idx.ToString()] = Heston.Price(OptionType.Call, F, K, DF, T, par, 4096);
                idx++;
            }
            output["heston"] = hp; output["heston_n4096"] = h4096;

            // Heston calibration on QL synthetic prices
            {
                var quotes = new List<HestonQuote>();
                foreach (var c in input["heston_cal"]!.AsArray())
                    quotes.Add(HestonQuote.FromPrice((double)c!["T"]!, (double)c["F"]!, (double)c["DF"]!, (double)c["K"]!, (double)c["price"]!,
                        (bool)c["call"]! ? OptionType.Call : OptionType.Put));
                var res = HestonCalibrator.Calibrate(quotes);
                var q = res.Parameters;
                output["heston_cal"] = new JsonObject { ["params"] = new JsonArray(q.V0, q.Kappa, q.Theta, q.Xi, q.Rho), ["rmse"] = res.RootMeanSquareError, ["converged"] = res.Converged };
            }

            // ------------------------------------------------------------ Hull-White
            {
                var hwIn = input["hw"]!;
                double r = (double)hwIn["rate"]!;
                var hwOut = new JsonArray();
                Func<double, double> df = t => Math.Exp(-r * t);
                Func<double, double> fwd = t => r;
                foreach (var pr in hwIn["params"]!.AsArray())
                {
                    var hw = new HullWhite((double)pr![0]!, (double)pr[1]!, df, fwd);
                    var o = new JsonObject();
                    var zc = new JsonArray(); var zp = new JsonArray(); var zr = new JsonArray();
                    foreach (var c in hwIn["zcb"]!.AsArray())
                    {
                        zc.Add(hw.ZeroCouponBondOption(OptionType.Call, (double)c!["T"]!, (double)c["S"]!, (double)c["K"]!));
                        zp.Add(hw.ZeroCouponBondOption(OptionType.Put, (double)c!["T"]!, (double)c["S"]!, (double)c["K"]!));
                    }
                    foreach (var c in hwIn["shortrate"]!.AsArray())
                        zr.Add(hw.ZeroCouponBondFromShortRate((double)c!["t"]!, (double)c["T"]!, (double)c["r"]!));
                    var cap = new JsonArray(); var flo = new JsonArray();
                    foreach (var c in hwIn["caps"]!.AsArray())
                    {
                        var s = Arr(c!["starts"]!); var e = Arr(c["ends"]!); var a = Arr(c["accruals"]!); double K = (double)c["K"]!;
                        cap.Add(hw.Cap(s, e, a, K)); flo.Add(hw.Floor(s, e, a, K));
                    }
                    var pay = new JsonArray(); var rec = new JsonArray();
                    foreach (var c in hwIn["swaptions"]!.AsArray())
                    {
                        double ex = (double)c!["expiry"]!; var pt = Arr(c["pay"]!); var ac = Arr(c["acc"]!); double K = (double)c["K"]!;
                        pay.Add(hw.Swaption(SwaptionType.Payer, ex, pt, ac, K));
                        rec.Add(hw.Swaption(SwaptionType.Receiver, ex, pt, ac, K));
                    }
                    o["zcb_call"] = zc; o["zcb_put"] = zp; o["zcb_r"] = zr; o["cap"] = cap; o["floor"] = flo; o["payer"] = pay; o["receiver"] = rec;
                    hwOut.Add(o);
                }
                output["hw"] = hwOut;

                // calibration: 9 payer swaptions priced by QL at the true parameters
                var init = new HullWhite(0.03, 0.005, df, fwd);
                var targets = new List<HullWhiteCalibrationTarget>();
                var sw = hwIn["swaptions"]!.AsArray(); var mk = input["hw_cal"]!.AsArray();
                for (int i = 0; i < sw.Count; i++)
                {
                    double ex = (double)sw[i]!["expiry"]!; var pt = Arr(sw[i]!["pay"]!); var ac = Arr(sw[i]!["acc"]!); double K = (double)sw[i]!["K"]!;
                    targets.Add(new HullWhiteCalibrationTarget(m => m.Swaption(SwaptionType.Payer, ex, pt, ac, K), (double)mk[i]!["market"]!));
                }
                var res = HullWhiteCalibrator.Calibrate(init, targets);
                output["hw_cal"] = new JsonObject { ["a"] = res.Model.MeanReversion, ["sigma"] = res.Model.Volatility, ["rmse"] = res.RootMeanSquareRelativeError };
            }

            // ------------------------------------------------------------ Monte Carlo
            const ulong Seed = 0x5EED_0044_C0FF_EE01UL;
            static void Normals(uint path, double[] dst, int count)
            {
                for (int block = 0, k = 0; k < count; ++block)
                {
                    Philox4x32x10.GenerateBlock(Seed, (ulong)block, path, 0, out uint r0, out uint r1, out uint r2, out uint r3);
                    Philox4x32x10.BoxMuller(r0, r1, out double z0, out double z1);
                    Philox4x32x10.BoxMuller(r2, r3, out double z2, out double z3);
                    if (k < count) dst[k++] = z0; if (k < count) dst[k++] = z1; if (k < count) dst[k++] = z2; if (k < count) dst[k++] = z3;
                }
            }
            // generic correlated GBM MC: payoff(path spots, layout t*D+d) -> discounted value
            static double[] RunMc(int paths, double[] s0, double[] vol, double[] q, double[,] corr, double r, double[] grid, Func<double[], double> payoff)
            {
                int D = s0.Length, steps = grid.Length - 1;
                var lower = CholeskyCorrelation.FromCorrelation(corr).Lower;
                var dt = new double[steps]; var rates = new double[steps];
                for (int t = 0; t < steps; t++) { dt[t] = grid[t + 1] - grid[t]; rates[t] = r; }
                var log0 = s0.Select(x => Math.Log(x)).ToArray();
                var values = new double[paths];
                Parallel.For(0, paths, () => (new double[steps * D], new double[(steps + 1) * D], new double[(steps + 1) * D]), (p, _, buf) =>
                {
                    var (z, lp, sp) = buf;
                    Normals((uint)p, z, steps * D);
                    CorrelatedLogNormalMath.DiffusePath(log0, vol, q, lower, D, dt, rates, steps, z, lp);
                    for (int k = 0; k < lp.Length; k++) sp[k] = Math.Exp(lp[k]);
                    values[p] = payoff(sp);
                    return buf;
                }, _ => { });
                return values;
            }
            static JsonArray Stat(double[] v)
            {
                double s = 0, ss = 0; foreach (var x in v) { s += x; ss += x * x; }
                int n = v.Length; double m = s / n;
                return new JsonArray(m, Math.Sqrt((ss / n - m * m) / (n - 1)));
            }
            {
                var mc = input["mc"]!; var mo = new JsonObject();
                double S = (double)mc["S"]!, r = (double)mc["r"]!, q = (double)mc["q"]!, vol = (double)mc["vol"]!; int N = (int)mc["paths"]!;
                var one = new double[,] { { 1.0 } };
                double[] s0 = { S }, v1 = { vol }, q1 = { q };
                double dfT = Math.Exp(-r * 1.0);
                mo["euro_call"] = Stat(RunMc(N, s0, v1, q1, one, r, new[] { 0.0, 1.0 }, p => dfT * Math.Max(p[1] - 100.0, 0.0)));
                var monthly = Arr(mc["monthly"]!); var fix = Enumerable.Range(1, 12).ToArray();
                mo["asian_geo"] = Stat(RunMc(N, s0, v1, q1, one, r, monthly, p => dfT * AsianMath.PathPayoff(p, fix, 12, 1, true, false, 100.0)));
                mo["asian_ari"] = Stat(RunMc(N, s0, v1, q1, one, r, monthly, p => dfT * AsianMath.PathPayoff(p, fix, 12, 1, false, false, 100.0)));
                double knownSum = (double)mc["knownSum"]!;
                int knownCount = (int)mc["knownCount"]!;
                foreach (int sign in new[] { 1, -1 })
                    mo[$"asian_seasoned_{sign}"] = Stat(RunMc(N, s0, v1, q1, one, r, monthly,
                        p => dfT * SeasonedAsianMath.PathPayoff(p, fix, knownSum, knownCount, 100.0, sign)));
                var daily = Arr(mc["daily"]!); var mon = Enumerable.Range(1, 365).ToArray();
                var disc = daily.Select(t => Math.Exp(-r * t)).ToArray();
                mo["bar_doc"] = Stat(RunMc(N, s0, v1, q1, one, r, daily, p => BarrierMath.PathPremium(p, daily, disc, mon, 365, 1, false, false, 100.0, 85.0, 0.0, vol, BarrierMonitoring.BridgeProbability, null)));
                mo["bar_uip"] = Stat(RunMc(N, s0, v1, q1, one, r, daily, p => BarrierMath.PathPremium(p, daily, disc, mon, 365, -1, true, true, 100.0, 120.0, 0.0, vol, BarrierMonitoring.BridgeProbability, null)));
                mo["bar_uoc_reb"] = Stat(RunMc(N, s0, v1, q1, one, r, daily, p => BarrierMath.PathPremium(p, daily, disc, mon, 365, 1, true, false, 100.0, 130.0, 2.0, vol, BarrierMonitoring.BridgeProbability, null)));
                double shift = LookbackMath.ContinuityShift(vol, 1.0 / 365.0);
                mo["lb_float"] = Stat(RunMc(N, s0, v1, q1, one, r, daily, p => dfT * LookbackMath.PathPayoff(p, mon, 365, true, 1, 0.0, 0.0, shift)));
                mo["lb_fixed"] = Stat(RunMc(N, s0, v1, q1, one, r, daily, p => dfT * LookbackMath.PathPayoff(p, mon, 365, false, 1, 100.0, 0.0, shift)));
                mo["lb_float_raw"] = Stat(RunMc(N, s0, v1, q1, one, r, daily, p => dfT * LookbackMath.PathPayoff(p, mon, 365, true, 1, 0.0, 0.0, 1.0)));
                var vg = Arr(mc["var_grid"]!);
                mo["varswap"] = Stat(RunMc(N, s0, v1, q1, one, r, vg, p => VarianceSwapMath.RealisedVariance(p, 252, 252.0, 0.0, 0.0)));

                // Continuous strip, q = 0 to match QuantLib's log-contract convention.
                double forward = S / dfT;
                var flat = new SviVolatilitySurface(new ConstantForwardCurve(forward), new[] { 1.0 },
                    new[] { new SviRawParameters(vol * vol, 0, 0, 0, 1) });
                var strikes = ArbitrageChecks.Grid(-2, 2, 4001).Select(k => forward * Math.Exp(k)).ToArray();
                output["variance_strip"] = VarianceSwapReplication.Replicate(flat, 1.0, dfT, strikes).FairVariance;

                var B = input["basket"]!; var bS = Arr(B["S"]!); var bw = Arr(B["w"]!); double rho = (double)B["rho"]!;
                var bc = new double[3, 3]; for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) bc[i, j] = i == j ? 1 : rho;
                double bdf = Math.Exp(-(double)B["r"]! * 1.0);
                mo["basket"] = Stat(RunMc((int)B["paths"]!, bS, Arr(B["vol"]!), Arr(B["q"]!), bc, (double)B["r"]!, new[] { 0.0, 1.0 },
                    p => bdf * MultiAssetMath.BasketPathPayoff(p, 3, 1, bw, new[] { 1.0, 1.0, 1.0 }, 1, false, (double)B["K"]!)));
                var Rb = input["rainbow"]!; double rr = (double)Rb["rho"]!; double rK = (double)Rb["K"]!;
                var rc = new double[,] { { 1, rr }, { rr, 1 } };
                double rdf = Math.Exp(-(double)Rb["r"]! * 1.0);
                foreach (var (key, sign, best) in new[] { ("best_call", 1, true), ("worst_call", 1, false), ("best_put", -1, true), ("worst_put", -1, false) })
                    mo[key] = Stat(RunMc((int)Rb["paths"]!, Arr(Rb["S"]!), Arr(Rb["vol"]!), Arr(Rb["q"]!), rc, (double)Rb["r"]!, new[] { 0.0, 1.0 },
                        p => rdf * MultiAssetMath.RainbowPathPayoff(p, 2, 1, new[] { 1.0, 1.0 }, sign, best, rK)));

                // Heston MC (full truncation Euler) - library step functions
                var H = input["heston_mc"]!; var hpar = Arr(H["p"]!); int steps = (int)H["steps"]!; int hn = (int)H["paths"]!;
                double hS = (double)H["S"]!, hr = (double)H["r"]!, hK = (double)H["K"]!, hT = (double)H["T"]!;
                double hdt = hT / steps, hsq = Math.Sqrt(hdt);
                var hv = new double[hn];
                Parallel.For(0, hn, () => new double[2 * steps], (pIdx, _, z) =>
                {
                    Normals((uint)pIdx, z, 2 * steps);
                    double lnS = Math.Log(hS), v = hpar[0];
                    for (int k = 0; k < steps; k++)
                    {
                        double zs = z[2 * k], zv = HestonStep.CorrelatedDriver(zs, z[2 * k + 1], hpar[4]);
                        lnS = HestonStep.LogSpotEuler(lnS, v, hr, hdt, hsq, zs);
                        v = HestonStep.FullTruncationEuler(v, hpar[1], hpar[2], hpar[3], hdt, hsq, zv);
                    }
                    hv[pIdx] = Math.Exp(-hr * hT) * Math.Max(Math.Exp(lnS) - hK, 0.0);
                    return z;
                }, _ => { });
                mo["heston_mc"] = Stat(hv);
                output["mc"] = mo;
            }

            // ------------------------------------------------------------ Longstaff-Schwartz
            // ------------------------------------------------------------ Longstaff-Schwartz
            // The LSM module depends on Hybridizer.Runtime.CUDAImports types (aligned storage), which do not load in an arm64 process.
            if (args.SkipLongstaffSchwartz)
            {
                output["ls_skipped"] = "Longstaff-Schwartz not run: arm64 process (Hybridizer.Runtime.CUDAImports does not load) or --skip-ls";
            }
            else
            {
                var lsOut = new JsonArray();
                foreach (var c in input["ls"]!.AsArray())
                {
                    try { lsOut.Add(Ls.Run(c!)); }
                    catch (Exception ex) { lsOut.Add(null); output["ls_error"] = ex.GetType().Name + ": " + ex.Message.Split('\n')[0]; }
                }
                output["ls"] = lsOut;
            }

            File.WriteAllText(args.OutputPath, output.ToJsonString());
        }

        private static class Ls
        {
            public static JsonArray Run(JsonNode c)
            {
                return Inner(c);
            }
            static JsonArray Inner(JsonNode c)
            {
                double S = (double)c["S"]!, K = (double)c["K"]!, r = (double)c["r"]!, vol = (double)c["vol"]!;
                var dates = c["dates"]!.AsArray().Select(x => (double)x!).ToArray();
                int n = (int)c["paths"]!, m = dates.Length;
                var sched = new PrecalculatedSchedule(dates);
                var udl = new ArrayDoubleSpot(n, m);
                var brownian = new ArrayBrownian(n, m);
                var z = new double[m - 1];
                for (int p = 0; p < n; p++)
                {
                    udl[p, 0] = Math.Log(S);
                    // reuse the Philox stream of the MC section, stream 2 to decorrelate
                    for (int block = 0, k = 0; k < m - 1; ++block)
                    {
                        Philox4x32x10.GenerateBlock(0x5EED_0044_C0FF_EE01UL, (ulong)block, (uint)p, 2, out uint r0, out uint r1, out uint r2, out uint r3);
                        Philox4x32x10.BoxMuller(r0, r1, out double z0, out double z1);
                        Philox4x32x10.BoxMuller(r2, r3, out double z2, out double z3);
                        foreach (var zz in new[] { z0, z1, z2, z3 }) if (k < m - 1) z[k++] = zz;
                    }
                    for (int t = 0; t < m - 1; t++) brownian[p, t] = z[t];
                }
                var volC = new ConstantVolatility { Volatility = vol };
                var rate = new ConstantRate { YearlyRate = r };
                new InFine.QuantFinance.Models.Diffusion.BlackScholesMerton<ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>(volC, rate, udl, brownian, sched).Simulate(0, n);
                var spot = new LogBasedSpot<ArrayDoubleSpot>(udl); var product = new InFine.QuantFinance.LongstaffSchwartz.AmericanPut { Strike = K, Spot = spot };
                var ls = new InFine.QuantFinance.LongstaffSchwartz.LongstaffSchwartz<LogBasedSpot<ArrayDoubleSpot>, ConstantRateDiscounting, InFine.QuantFinance.LongstaffSchwartz.AmericanPut,
                    InFine.QuantFinance.LongstaffSchwartz.QuadraticUnivariateRegressorStruct, InFine.QuantFinance.Scheduling.SequentialExecutor>();
                ls._dates = dates;
                ls._exercise = new Hybridizer.Runtime.CUDAImports.alignedstorage_int(n);
                ls._premium = new Hybridizer.Runtime.CUDAImports.alignedstorage_double(n);
                ls._simulationCount = n; ls._datesCount = m;
                ls.discounting = new ConstantRateDiscounting(r, sched);
                ls.observable = spot; ls.product = product;
                ls.regressor = new InFine.QuantFinance.LongstaffSchwartz.QuadraticUnivariateRegressorStruct();
                ls.executor = new InFine.QuantFinance.Scheduling.SequentialExecutor();
                ls.Calculate(ls.GetHelperSerialReduction());
                double price = ls.res[0] / n;
                var v = new double[n];
                for (int p = 0; p < n; p++) v[p] = ls._premium[p] * Math.Exp(-r * dates[ls._exercise[p]]);
                var st = Stat2(v);
                if (Math.Abs(st.mean - price) > 1e-9 * Math.Max(1, price)) throw new Exception($"per-path mean {st.mean} != res {price}");
                return new JsonArray(price, st.se);
            }
            static (double mean, double se) Stat2(double[] v)
            {
                double s = 0, ss = 0; foreach (var x in v) { s += x; ss += x * x; }
                int n = v.Length; double m = s / n; return (m, Math.Sqrt((ss / n - m * m) / (n - 1)));
            }
        }
    }
}
