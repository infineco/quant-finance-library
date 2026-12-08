using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using InFine.QuantFinance.Volatility;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>Dupire local volatility on an SSVI surface (<c>LocalVolatilitySurface</c>, linear theta).</summary>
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
            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(new { localVol = vol, regular }));
        }
    }
}
