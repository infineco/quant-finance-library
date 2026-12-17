using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.QuantLibParity
{
    internal static class EuropeanDigitalsArea
    {
        public static void Run(AreaArgs args)
        {
            var rows = new List<object>();
            const double spot = 100;
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
            foreach (var (strike, days, rate, yieldRate, vol, payout) in new[] {
                (99.9999, 7, -0.01, 0.02, 0.25, 10.0),
                (100.0, 365, 0.025, 0.01, 0.2, 1.0),
                (75.0, 730, 0.03, 0.0, 0.15, 3.5),
                (135.0, 180, -0.005, 0.04, 0.3, 5.0) })
            {
                double t = days / 365.0;
                double cash = EuropeanDigital.CashOrNothing(type, spot, strike, t, rate, yieldRate, vol, payout);
                double asset = EuropeanDigital.AssetOrNothing(type, spot, strike, t, rate, yieldRate, vol);
                rows.Add(new { side = type.ToString(), spot, strike, days, rate, yieldRate, vol, payout, cash, asset });
            }
            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(rows));
        }
    }
}
