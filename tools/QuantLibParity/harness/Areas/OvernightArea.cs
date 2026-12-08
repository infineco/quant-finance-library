using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using InFine.QuantFinance.Market;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>Market: compounded overnight coupons (OvernightIndex, OvernightIndexedCoupon) on a log-linear discount curve.</summary>
    internal static class OvernightArea
    {
        private const double Notional = 1e6;

        public static void Run(AreaArgs args)
        {
            var inputs = JsonDocument.Parse(File.ReadAllText(args.InputsPath)).RootElement;
            var results = new List<object>();
            foreach (var c in inputs.GetProperty("cases").EnumerateArray())
            {
                var valuation = DateOnly.ParseExact(c.GetProperty("valuation").GetString(), "yyyy-MM-dd");
                var index = c.GetProperty("index").GetString() == "SOFR" ? OvernightIndex.Sofr() : OvernightIndex.Estr();
                foreach (var f in c.GetProperty("fixings").EnumerateObject())
                    index.AddFixing(DateOnly.ParseExact(f.Name, "yyyy-MM-dd"), f.Value.GetDouble());
                var pillars = c.GetProperty("pillar_days").EnumerateArray().Select(o => valuation.AddDays(o.GetInt32())).ToArray();
                var dfs = c.GetProperty("discount_factors").EnumerateArray().Select(o => o.GetDouble()).ToArray();
                var curve = new InterpolatedDiscountCurve(valuation, DayCounter.Actual365Fixed, pillars, dfs, CurveInterpolation.LogLinearDiscount);
                var start = DateOnly.ParseExact(c.GetProperty("start").GetString(), "yyyy-MM-dd");
                var end = DateOnly.ParseExact(c.GetProperty("end").GetString(), "yyyy-MM-dd");
                try
                {
                    var coupon = new OvernightIndexedCoupon(index, start, end, end, Notional, c.GetProperty("spread").GetDouble(),
                        c.GetProperty("lookback").GetInt32(), c.GetProperty("lockout").GetInt32(), c.GetProperty("shift").GetBoolean());
                    results.Add(new
                    {
                        rate = coupon.Rate(curve, valuation),
                        amount = coupon.Amount(curve, valuation),
                        fixing_days = coupon.FixingDates.Count,
                    });
                }
                catch (ArgumentException e)
                {
                    results.Add(new { error = e.GetType().Name + ": " + e.Message });
                }
            }
            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(new { results }));
        }
    }
}
