using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Pde;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>
    /// Finite-difference engines: Black-Scholes vanilla (European, American, Bermudan, discrete dividends) and continuous
    /// barrier options. The cases come from the Python side; each carries its own grid size and the harness returns the
    /// price at the spot.
    /// </summary>
    internal static class PdeArea
    {
        public static void Run(AreaArgs args)
        {
            var inp = JsonDocument.Parse(File.ReadAllText(args.InputsPath)).RootElement;
            var prices = new List<double>();
            foreach (var c in inp.GetProperty("cases").EnumerateArray())
            {
                if (c.GetProperty("kind").GetString() == "heston")
                {
                    prices.Add(Heston(c));
                    continue;
                }
                var options = new PdeOptions { TimeSteps = c.GetProperty("steps").GetInt32(), SpaceNodes = c.GetProperty("nodes").GetInt32() };
                var type = c.GetProperty("type").GetString() == "call" ? OptionType.Call : OptionType.Put;
                double strike = c.GetProperty("strike").GetDouble(), maturity = c.GetProperty("days").GetInt32() / 365.0;
                var dividends = new List<Dividend>();
                if (c.TryGetProperty("dividends", out var divs))
                {
                    foreach (var d in divs.EnumerateArray())
                        dividends.Add(new Dividend(d[0].GetInt32() / 365.0, d[1].GetDouble()));
                }
                var market = PdeMarket.BlackScholes(c.GetProperty("spot").GetDouble(), c.GetProperty("r").GetDouble(),
                    c.GetProperty("q").GetDouble(), c.GetProperty("vol").GetDouble(), dividends);
                switch (c.GetProperty("kind").GetString())
                {
                    case "vanilla":
                        var engine = new FdBlackScholesVanillaEngine(market, options);
                        var exercise = c.GetProperty("exercise").GetString();
                        PdeResult result = exercise == "american" ? engine.American(type, strike, maturity)
                            : exercise == "bermudan" ? engine.Bermudan(type, strike, maturity,
                                c.GetProperty("exerciseDays").EnumerateArray().Select(e => e.GetInt32() / 365.0).ToArray())
                            : engine.European(type, strike, maturity);
                        prices.Add(result.Price);
                        break;
                    case "barrier":
                        prices.Add(new FdBlackScholesBarrierEngine(market, options).Price(type, strike,
                            Enum.Parse<BarrierType>(c.GetProperty("barrierType").GetString()), c.GetProperty("barrier").GetDouble(),
                            c.GetProperty("rebate").GetDouble(), maturity).Price);
                        break;
                    default:
                        throw new InvalidOperationException("unknown pde case kind " + c.GetProperty("kind").GetString());
                }
            }
            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(new { prices }));
        }

        private static double Heston(JsonElement c)
        {
            var parameters = new HestonParameters(c.GetProperty("v0").GetDouble(), c.GetProperty("kappa").GetDouble(),
                c.GetProperty("theta").GetDouble(), c.GetProperty("xi").GetDouble(), c.GetProperty("rho").GetDouble());
            var options = new FdHestonOptions
            {
                TimeSteps = c.GetProperty("steps").GetInt32(),
                SpaceNodes = c.GetProperty("nodes").GetInt32(),
                VarianceNodes = c.GetProperty("varianceNodes").GetInt32(),
            };
            var engine = new FdHestonVanillaEngine(c.GetProperty("spot").GetDouble(), parameters, c.GetProperty("r").GetDouble(),
                c.GetProperty("q").GetDouble(), options);
            var type = c.GetProperty("type").GetString() == "call" ? OptionType.Call : OptionType.Put;
            double strike = c.GetProperty("strike").GetDouble(), maturity = c.GetProperty("days").GetInt32() / 365.0;
            return c.GetProperty("exercise").GetString() == "american"
                ? engine.American(type, strike, maturity).Price
                : engine.European(type, strike, maturity).Price;
        }
    }
}
