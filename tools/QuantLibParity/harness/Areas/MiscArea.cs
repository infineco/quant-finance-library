using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using InFine.QuantFinance.Numerics;
using InFine.QuantFinance.Random;
using InFine.QuantFinance.Random.QuasiRandom;
using InFine.QuantFinance.Risk;
using InFine.QuantFinance.TimeSeries;
using InFine.QuantFinance.Volatility;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>Volatility (SVI), Random (Sobol, Brownian bridge), Numerics (linear algebra, interpolation, optimisers), Risk statistics, TimeSeries distributions.</summary>
    internal static class MiscArea
    {
        public static void Run(AreaArgs args)
        {
            var inp = JsonDocument.Parse(File.ReadAllText(args.InputsPath)).RootElement;
            double[] Arr(string k) => inp.GetProperty(k).EnumerateArray().Select(e => e.GetDouble()).ToArray();
            double[,] Mat(string k)
            {
                var rows = inp.GetProperty(k).EnumerateArray().Select(r => r.EnumerateArray().Select(e => e.GetDouble()).ToArray()).ToArray();
                var m = new double[rows.Length, rows[0].Length]; for (int i = 0; i < rows.Length; i++) for (int j = 0; j < rows[0].Length; j++) m[i, j] = rows[i][j]; return m;
            }
            double[][] J(double[,] m) => Enumerable.Range(0, m.GetLength(0)).Select(i => Enumerable.Range(0, m.GetLength(1)).Select(j => m[i, j]).ToArray()).ToArray();
            var o = new Dictionary<string, object>();

            // ---- Sobol (unscrambled, Joe-Kuo D6) : integer points, indices 1..1024, dims 0..49 ; dim 1110 for 256 points
            var dirs = Sobol.CreateDirectionNumbers(Sobol.MaxDimension);
            var sob = new List<uint[]>();
            for (uint n = 1; n <= 1024; n++) { var p = new uint[50]; for (int d = 0; d < 50; d++) p[d] = Sobol.Point(n, d, dirs); sob.Add(p); }
            o["sobol_int_50x1024"] = sob;
            o["sobol_int_dim1110"] = Enumerable.Range(1, 256).Select(n => Sobol.Point((uint)n, 1110, dirs)).ToArray();
            // generator walk (incremental Gray code) for 1111 dims, points 1..64
            var gen = new SobolGenerator(1111); var buf = new uint[1111]; // first NextPoint returns index 1 (origin is never emitted)
            var walk = new List<uint[]>(); for (int i = 0; i < 64; i++) { gen.NextPoint(buf); walk.Add((uint[])buf.Clone()); }
            o["sobol_gen_1111x64"] = walk;
            o["sobol_gauss_5x64"] = Enumerable.Range(1, 64).Select(n => Enumerable.Range(0, 5).Select(d => Sobol.Gaussian((uint)n, d, dirs, 0)).ToArray()).ToArray();
            o["sobol_unif_5x64"] = Enumerable.Range(1, 64).Select(n => Enumerable.Range(0, 5).Select(d => Sobol.ToUniform(Sobol.Point((uint)n, d, dirs))).ToArray()).ToArray();

            // ---- Brownian bridge
            var bt = Arr("bridge_times"); var bz = Arr("bridge_z");
            var bb = new BrownianBridge(bt);
            var w = new double[bt.Length]; bb.BuildPath(bz, w);
            var inc = (double[])w.Clone(); BrownianBridge.PathToStandardIncrements(bt.Length, bb.InverseSqrtDt, inc, 0, 1);
            o["bb_bridgeIndex"] = bb.BridgeIndex; o["bb_leftIndex"] = bb.LeftIndex; o["bb_rightIndex"] = bb.RightIndex;
            o["bb_leftWeight"] = bb.LeftWeight; o["bb_rightWeight"] = bb.RightWeight; o["bb_stdDev"] = bb.StdDev;
            o["bb_path"] = w; o["bb_increments"] = inc;

            // ---- Linear algebra
            var spd = Mat("spd");
            o["chol_L"] = J(Cholesky.Factor(spd));
            var eig = SymmetricEigen.Decompose(spd);
            o["eig_values"] = eig.Values; o["eig_vectors"] = J(eig.Vectors);
            var nc = NearestMatrix.Correlation(Mat("badcorr"));
            o["nearcorr"] = J(nc.Matrix); o["nearcorr_iter"] = nc.Iterations; o["nearcorr_conv"] = nc.Converged;

            // ---- Interpolation
            var xs = Arr("xs"); var xq = Arr("xq");
            foreach (var key in new[] { "ys_mono", "ys_wavy" })
            {
                var ys = Arr(key); int n = xs.Length;
                o[$"lin_{key}"] = xq.Select(q => InterpolationKernels.LinearValue(xs, ys, n, q)).ToArray();
                var sb = new double[n]; InterpolationKernels.BesselSlopes(xs, ys, n, sb);
                var sm = new double[n]; InterpolationKernels.MonotoneCubicSlopes(xs, ys, n, sm);
                o[$"bessel_{key}"] = xq.Select(q => InterpolationKernels.HermiteValue(xs, ys, sb, n, q)).ToArray();
                o[$"bessel_d_{key}"] = xq.Select(q => InterpolationKernels.HermiteDerivative(xs, ys, sb, n, q)).ToArray();
                o[$"mono_{key}"] = xq.Select(q => InterpolationKernels.HermiteValue(xs, ys, sm, n, q)).ToArray();
                o[$"mono_slopes_{key}"] = sm; o[$"bessel_slopes_{key}"] = sb;
            }

            // ---- Optimisers on Rosenbrock
            var lm = LevenbergMarquardt.Minimize((p, r) => { r[0] = 10 * (p[1] - p[0] * p[0]); r[1] = 1 - p[0]; }, new[] { -1.2, 1.0 }, 2);
            o["lm_rosen"] = lm.Parameters; o["lm_rosen_cost"] = lm.Cost;
            // exponential fit y = a exp(-b x) + c on deterministic noisy data
            var fx = Enumerable.Range(0, 30).Select(i => 0.25 * i).ToArray();
            var fy = fx.Select((x, i) => 2.5 * Math.Exp(-0.8 * x) + 0.3 + 0.01 * Math.Sin(7.0 * i)).ToArray();
            var lm2 = LevenbergMarquardt.Minimize((p, r) => { for (int i = 0; i < fx.Length; i++) r[i] = p[0] * Math.Exp(-p[1] * fx[i]) + p[2] - fy[i]; }, new[] { 1.0, 0.3, 0.0 }, fx.Length);
            o["lm_expfit"] = lm2.Parameters; o["lm_expfit_cost"] = lm2.Cost; o["fit_x"] = fx; o["fit_y"] = fy;
            var bf = Bfgs.Minimize(x => 100 * Math.Pow(x[1] - x[0] * x[0], 2) + Math.Pow(1 - x[0], 2), new[] { -1.2, 1.0 });
            o["bfgs_rosen"] = bf.X; o["bfgs_rosen_value"] = bf.Value;

            // ---- SVI
            var sv = inp.GetProperty("svi");
            double a = sv.GetProperty("a").GetDouble(), b = sv.GetProperty("b").GetDouble(), rho = sv.GetProperty("rho").GetDouble(),
                   m = sv.GetProperty("m").GetDouble(), sig = sv.GetProperty("sigma").GetDouble(), t = sv.GetProperty("t").GetDouble(), F = sv.GetProperty("forward").GetDouble();
            var strikes = sv.GetProperty("strikes").EnumerateArray().Select(e => e.GetDouble()).ToArray();
            var svi = new SviRawParameters(a, b, rho, m, sig);
            var vols = strikes.Select(K => Math.Sqrt(svi.TotalVariance(Math.Log(K / F)) / t)).ToArray();
            o["svi_vol"] = vols; o["svi_w"] = strikes.Select(K => svi.TotalVariance(Math.Log(K / F))).ToArray();
            // calibrate on quotes = SVI vols perturbed deterministically
            var qv = vols.Select((v, i) => v + 0.002 * Math.Sin(3.0 * i)).ToArray();
            var cal = SviCalibrator.Calibrate(new SmileQuotes(t, F, strikes, qv));
            var cp = cal.Parameters;
            o["svi_quotes"] = qv;
            o["svi_fit_params"] = new[] { cp.A, cp.B, cp.Sigma, cp.Rho, cp.M };
            o["svi_fit_vol"] = strikes.Select(K => Math.Sqrt(cp.TotalVariance(Math.Log(K / F)) / t)).ToArray();
            o["svi_fit_rmse_w"] = cal.RootMeanSquareTotalVarianceError;

            // ---- Distributions
            var tp = Arr("t_points"); var td = Arr("t_dofs");
            o["student_cdf"] = td.Select(d => tp.Select(x => StudentT.Cdf(x, d)).ToArray()).ToArray();
            var chi = Arr("chi_points");
            o["chi1_cdf"] = chi.Select(ChiSquared.Cdf1).ToArray(); o["chi1_sf"] = chi.Select(ChiSquared.Survival1).ToArray(); o["chi2_sf"] = chi.Select(ChiSquared.Survival2).ToArray();
            var lg = typeof(StudentT).Assembly.GetType("InFine.QuantFinance.TimeSeries.SpecialFunctions")!.GetMethod("LogGamma", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
            o["loggamma"] = Arr("loggamma_points").Select(x => (double)lg.Invoke(null, new object[] { x })!).ToArray();

            // ---- Risk
            var conf = Arr("confidences");
            foreach (var key in new[] { "pnl1000", "pnl250" })
            {
                var pnl = Arr(key);
                o[$"hvar_lower_{key}"] = conf.Select(c => HistoricalRisk.Measures(pnl, c, QuantileMethod.Lower).Var).ToArray();
                o[$"hvar_linear_{key}"] = conf.Select(c => HistoricalRisk.Measures(pnl, c, QuantileMethod.Linear).Var).ToArray();
                o[$"hes_{key}"] = conf.Select(c => HistoricalRisk.Measures(pnl, c).ExpectedShortfall).ToArray();
                double mean = pnl.Average(); double sd = Math.Sqrt(pnl.Sum(x => (x - mean) * (x - mean)) / (pnl.Length - 1));
                o[$"pvar_{key}"] = conf.Select(c => ParametricRisk.Normal(sd, c, mean).Var).ToArray();
                o[$"pes_{key}"] = conf.Select(c => ParametricRisk.Normal(sd, c, mean).ExpectedShortfall).ToArray();
            }
            o["cov_sample"] = J(Covariance.Sample(Mat("returns")));

            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(o));
        }
    }
}
