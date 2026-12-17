using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>Closed-form equity formulas: Black-Scholes, Black-76, barriers, Asians, lookbacks, Margrabe, Stulz, normal distributions.</summary>
    internal static class ClosedFormArea
    {
        public static void Run(AreaArgs args)
        {

            var rows = new List<Dictionary<string, object>>();
            void Emit(string kind, object p, object v) => rows.Add(new() { ["kind"] = kind, ["p"] = p, ["v"] = v });
            OptionType OT(int s) => s > 0 ? OptionType.Call : OptionType.Put;

            // --- Black-Scholes price + Greeks
            var bs = new (int s, double S, double K, int days, double r, double q, double vol)[] {
              (1,100,100,365,0.025,0.01,0.2), (-1,100,100,365,0.025,0.01,0.2), (1,100,120,30,0.05,0.0,0.3),
              (-1,100,80,1825,0.03,0.02,0.15), (1,100,70,730,-0.005,0.01,0.4) };
            foreach (var c in bs)
            {
                double T = c.days / 365.0;
                var g = BlackScholes.Greeks(OT(c.s), c.S, c.K, T, c.r, c.q, c.vol);
                Emit("bs", new { c.s, c.S, c.K, c.days, c.r, c.q, c.vol }, new { g.Price, g.Delta, g.Gamma, g.Vega, g.Theta, g.Rho, g.DividendRho, g.Vanna, g.Volga, g.DualDelta });
                double iv = ImpliedVolatility.BlackScholes(c.S, c.K, T, c.r, c.q, g.Price, OT(c.s));
                Emit("bs_iv", new { c.s, c.S, c.K, c.days, c.r, c.q, c.vol }, new { price = g.Price, iv });
            }
            // deep OTM / ITM implied vol
            var ivx = new (int s, double S, double K, int days, double r, double q, double vol)[] {
              (1,100,200,91,0.02,0.0,0.2), (-1,100,40,182,0.02,0.0,0.25), (-1,100,150,365,0.02,0.0,0.1), (1,100,100,1,0.0,0.0,0.05) };
            foreach (var c in ivx)
            {
                double T = c.days / 365.0;
                double p = BlackScholes.Price(OT(c.s), c.S, c.K, T, c.r, c.q, c.vol);
                double iv = ImpliedVolatility.BlackScholes(c.S, c.K, T, c.r, c.q, p, OT(c.s));
                Emit("bs_iv", new { c.s, c.S, c.K, c.days, c.r, c.q, c.vol }, new { price = p, iv });
            }
            // Compensated Merton jumps, including a mean count beyond exp(-lambda*T) underflow.
            foreach (var jumps in new[] { new MertonJumpParameters(1.7, -0.14, 0.28), new MertonJumpParameters(1000, 0.003, 0.012) })
                foreach (double T in new[] { 0.25, 1.0 })
                    foreach (double K in new[] { 80.0, 100, 125 })
                        foreach (int s in new[] { 1, -1 })
                        {
                            var result = MertonJumpDiffusion.Price(OT(s), 100, K, T, 0.03, 0.01, 0.2, jumps);
                            if (!result.Converged) throw new InvalidOperationException("Merton tail budget exhausted.");
                            Emit("merton", new { s, K, T, jumps.Intensity, jumps.LogMean, jumps.LogVolatility }, new { result.Price });
                        }
            // --- Black-76
            var b76 = new (int s, double F, double K, int days, double r, double vol)[] {
              (1,100,100,365,0.03,0.2), (-1,50,55,182,0.01,0.35), (1,0.03,0.025,3650,0.02,0.25) };
            foreach (var c in b76)
            {
                double T = c.days / 365.0;
                var g = Black76.Greeks(OT(c.s), c.F, c.K, c.r, T, c.vol);
                Emit("b76", new { c.s, c.F, c.K, c.days, c.r, c.vol }, new { g.Price, g.Delta, g.Gamma, g.Vega, g.Theta, g.Rho, g.Vanna, g.Volga, g.DualDelta });
                double iv = ImpliedVolatility.Black76(c.F, c.K, T, Math.Exp(-c.r * T), g.Price, OT(c.s));
                Emit("b76_iv", new { c.s, c.F, c.K, c.days, c.r, c.vol }, new { price = g.Price, iv });
            }
            // --- Barriers (Haug 4.17 table inputs)
            foreach (double K in new[] { 90.0, 110.0 })
                foreach (bool up in new[] { false, true })
                    foreach (bool isIn in new[] { false, true })
                        foreach (int s in new[] { 1, -1 })
                        {
                            double H = up ? 105 : 95;
                            double p = BarrierKernels.Price(s, up, isIn, 100, K, H, 3.0, 0.5, 0.08, 0.04, 0.25);
                            Emit("barrier", new { s, up, isIn, S = 100.0, K, H, rebate = 3.0, T = 0.5, r = 0.08, q = 0.04, vol = 0.25 }, new { price = p });
                        }
            // edge: spot very close to barrier, no rebate, longer maturity
            foreach (var (s, up, isIn, K, H) in new[] { (1, false, false, 100.0, 99.9), (-1, true, false, 100.0, 100.1), (1, true, true, 90.0, 140.0), (-1, false, true, 105.0, 60.0) })
            {
                double p = BarrierKernels.Price(s, up, isIn, 100, K, H, 0.0, 2.0, 0.03, 0.01, 0.3);
                Emit("barrier", new { s, up, isIn, S = 100.0, K, H, rebate = 0.0, T = 2.0, r = 0.03, q = 0.01, vol = 0.3 }, new { price = p });
            }
            // --- Asians
            foreach (int s in new[] { 1, -1 })
            {
                double T = 1.0, r = 0.05, q = 0.02, vol = 0.3, S0 = 100, K = 95;
                Emit("asian_cont_geo", new { s, S = S0, K, T, r, q, vol }, new { price = AsianKernels.GeometricPriceContinuous(s, S0, K, T, r, q, vol) });
                int[] fixDays = Enumerable.Range(1, 12).Select(k => 30 * k).ToArray();
                double[] ft = fixDays.Select(d => d / 365.0).ToArray();
                double Tm = 360 / 365.0;
                Emit("asian_disc_geo", new { s, S = S0, K, fixDays, payDays = 360, r, q, vol },
                     new
                     {
                         price = AsianKernels.GeometricPrice(s, S0, K, Tm, ft, ft.Length, r, q, vol),
                         priceEq = AsianKernels.GeometricPriceEquallySpaced(s, S0, K, Tm, 12, r, q, vol)
                     });
                Emit("asian_disc_geo_strike", new { s, S = S0, fixDays, payDays = 360, r, q, vol },
                     new { price = AsianKernels.GeometricAverageStrikePrice(s, S0, Tm, ft, ft.Length, r, q, vol) });
                int[] fixDays0 = Enumerable.Range(0, 13).Select(k => 30 * k).ToArray();
                double[] ft0 = fixDays0.Select(d => d / 365.0).ToArray();
                Emit("asian_disc_geo_strike", new { s, S = S0, fixDays = fixDays0, payDays = 360, r, q, vol },
                     new { price = AsianKernels.GeometricAverageStrikePrice(s, S0, Tm, ft0, ft0.Length, r, q, vol) });
            }
            // --- Lookbacks
            var lb = new (int s, double S, double ext, double K, double T, double r, double q, double vol)[] {
              (1,100,100,0,0.5,0.06,0.02,0.25), (-1,100,100,0,0.5,0.06,0.02,0.25), (1,100,90,0,1.0,0.04,0.0,0.3), (-1,100,115,0,1.0,0.04,0.0,0.3),
              (1,100,100,0,1.0,0.05,0.05,0.2) };
            foreach (var c in lb)
                Emit("lb_float", new { c.s, c.S, c.ext, c.K, c.T, c.r, c.q, c.vol }, new { price = LookbackKernels.FloatingStrikePrice(c.s, c.S, c.ext, c.T, c.r, c.q, c.vol) });
            var lbf = new (int s, double S, double ext, double K, double T, double r, double q, double vol)[] {
              (1,100,100,100,0.5,0.06,0.02,0.25), (-1,100,100,100,0.5,0.06,0.02,0.25), (1,100,110,105,1.0,0.04,0.0,0.3), (-1,100,92,95,1.0,0.04,0.0,0.3),
              (1,100,100,95,1.0,0.03,0.03,0.2) };
            foreach (var c in lbf)
                Emit("lb_fixed", new { c.s, c.S, c.ext, c.K, c.T, c.r, c.q, c.vol }, new { price = LookbackKernels.FixedStrikePrice(c.s, c.S, c.K, c.ext, c.T, c.r, c.q, c.vol) });
            // --- Margrabe & Stulz
            foreach (double rho in new[] { 0.5, -0.3 })
                Emit("margrabe", new { S1 = 100.0, S2 = 95.0, T = 1.0, q1 = 0.02, q2 = 0.03, v1 = 0.25, v2 = 0.2, rho, r = 0.05 },
                     new { price = MultiAssetKernels.ExchangePrice(100, 95, 1.0, 0.02, 0.03, 0.25, 0.2, rho) });
            foreach (bool mx in new[] { true, false })
                foreach (int s in new[] { 1, -1 })
                    foreach (double K in new[] { 100.0, 90.0 })
                        Emit("stulz", new { s, max = mx, S1 = 100.0, S2 = 105.0, K, T = 1.0, r = 0.05, q1 = 0.01, q2 = 0.02, v1 = 0.2, v2 = 0.3, rho = 0.4 },
                             new { price = MultiAssetKernels.MinMaxPrice(s, mx, 100, 105, K, 1.0, 0.05, 0.01, 0.02, 0.2, 0.3, 0.4) });
            // --- Normal distributions
            foreach (double x in new[] { -37.0, -20.0, -8.0, -3.0, -1.0, 0.0, 0.5, 2.0, 6.0 })
                Emit("ncdf", new { x }, new { cdf = NormalDistribution.Cdf(x), pdf = NormalDistribution.Pdf(x) });
            foreach (double p in new[] { 1e-300, 1e-12, 1e-6, 0.01, 0.3, 0.5, 0.8, 0.999999 })
                Emit("ninv", new { p }, new { inv = NormalDistribution.InverseCdf(p) });
            foreach (var (a, b, rho) in new[] { (0.0, 0.0, 0.5), (1.0, -0.5, 0.3), (-2.0, -1.5, 0.95), (0.3, 0.2, -0.99), (-1.0, 2.0, 0.0), (1.5, 1.5, 0.9999), (-3.0, -3.0, -0.5) })
                Emit("bvn", new { a, b, rho }, new { cdf = BivariateNormalDistribution.Cdf(a, b, rho) });


            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(rows, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
        }
    }
}
