using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Pde;
using InFine.QuantFinance.Volatility;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>
    /// Dupire local volatility on an SSVI surface (<c>LocalVolatilitySurface</c>, linear theta) and the finite-difference prices
    /// under it (<c>FdBlackScholesVanillaEngine</c> with <c>LocalVolatilities.FromSurface</c>).
    /// </summary>
    internal static class LocalVolArea
    {
        /// <summary>F(t) = S exp((r - q) t).</summary>
        private sealed class CarryForward : IForwardCurve
        {
            private readonly double _spot, _carry;

            public CarryForward(double spot, double carry)
            {
                _spot = spot;
                _carry = carry;
            }

            public double Forward(double t) => _spot * Math.Exp(_carry * t);
        }

        public static void Run(AreaArgs args)
        {
            var inp = JsonDocument.Parse(File.ReadAllText(args.InputsPath)).RootElement;
            double[] Arr(string k) => inp.GetProperty(k).EnumerateArray().Select(e => e.GetDouble()).ToArray();
            double spot = inp.GetProperty("spot").GetDouble(), r = inp.GetProperty("r").GetDouble(), q = inp.GetProperty("q").GetDouble();
            var surface = new SsviVolatilitySurface(new CarryForward(spot, r - q),
                new SsviParameters(inp.GetProperty("rho").GetDouble(), inp.GetProperty("eta").GetDouble(), inp.GetProperty("gamma").GetDouble()),
                Arr("pillars"), Arr("thetas"));
            var local = new LocalVolatilitySurface(surface);
            double[] ts = Arr("t"), ks = Arr("strike");
            var vol = new double[ts.Length];
            var regular = new bool[ts.Length];
            for (int i = 0; i < ts.Length; i++)
            {
                vol[i] = local.LocalVolatility(ts[i], ks[i]);
                regular[i] = local.EvaluateAtLevel(ts[i], ks[i]).IsRegular;
            }

            // European prices by the PDE under the local volatility, on the grid sizes of the QuantLib engine.
            double[] pdeT = Arr("pdeT"), pdeK = Arr("pdeStrike"), pdeSign = Arr("pdeSign");
            var options = new PdeOptions
            {
                TimeSteps = inp.GetProperty("pdeTimeSteps").GetInt32(),
                SpaceNodes = inp.GetProperty("pdeSpaceNodes").GetInt32(),
                DampingSteps = inp.GetProperty("pdeDampingSteps").GetInt32(),
            };
            var market = new PdeMarket(spot, LocalVolatilities.FromSurface(local), new FlatRate(r), new FlatRate(q));
            var engine = new FdBlackScholesVanillaEngine(market, options);
            var pdePrice = new double[pdeT.Length];
            for (int i = 0; i < pdeT.Length; i++)
                pdePrice[i] = engine.European(pdeSign[i] > 0 ? OptionType.Call : OptionType.Put, pdeK[i], pdeT[i]).Price;
            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(new { localVol = vol, regular, pdePrice }));
        }
    }
}
