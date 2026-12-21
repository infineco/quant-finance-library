using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.QuantLibParity
{
    internal static class SabrArea
    {
        public static void Run(AreaArgs args)
        {
            using var inputs = JsonDocument.Parse(File.ReadAllText(args.InputsPath));
            var rows = new List<object>();
            foreach (var c in inputs.RootElement.EnumerateArray())
            {
                double Read(string key) => c.GetProperty(key).GetDouble();
                double f = Read("f"), t = Read("t"), shift = Read("shift");
                var p = new SabrParameters(Read("a"), Read("b"), Read("r"), Read("n"));
                var strikes = c.GetProperty("strikes").EnumerateArray().Select(x => x.GetDouble()).ToArray();
                var quotes = c.GetProperty("vols").EnumerateArray().Select(x => c.GetProperty("kind").GetString() switch
                {
                    "normal" => VolatilityQuote.Normal(x.GetDouble()),
                    "shifted" => VolatilityQuote.ShiftedLognormal(x.GetDouble(), shift),
                    _ => VolatilityQuote.Lognormal(x.GetDouble())
                }).ToArray();
                double[] Vols(SabrParameters parameters) =>
                    strikes.Select(k => parameters.Quote(f, k, t, quotes[0].Type, shift).Volatility).ToArray();

                double[] fit = Array.Empty<double>();
                if (p.Nu > 0)
                {
                    var initial = new SabrParameters(0.8 * p.Alpha, p.Beta, 0, 0.3);
                    var result = SabrBatch.Fit(new SabrSmile(f, t, strikes, quotes, initial), 1e-12);
                    if (result.Status != SabrStatus.Converged) throw new InvalidOperationException(result.Status.ToString());
                    fit = Vols(result.Parameters.Value);
                }
                rows.Add(new { model = Vols(p), fit });
            }
            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(rows));
        }
    }
}
