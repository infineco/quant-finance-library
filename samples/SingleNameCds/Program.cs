using System;
using System.Linq;
using InFine.QuantFinance.Market;

var reference = new DateOnly(2024, 2, 27);
var step = new DateOnly(2024, 2, 28);
var settlement = new DateOnly(2024, 3, 4);
DateOnly[] maturities = [new(2025, 3, 20), new(2027, 6, 20), new(2030, 12, 20)];
double[] spreads = [0.01, 0.013, 0.016];
var discount = new FlatForward(reference, 0.035, DayCounter.Actual365Fixed);
var inputs = new CdsQuoteCurve(discount, maturities.Select((m, i) => new CdsQuote(
    new CreditDefaultSwap(step, settlement, m, 0.01, accrualOnDefault: i != 2,
        premiumDayCounter: i == 1 ? DayCounter.Actual365Fixed : DayCounter.Actual360), spreads[i])));
var curve = inputs.Bootstrap();
foreach (var q in inputs.Quotes)
    Console.WriteLine($"{q.Instrument.Maturity:yyyy-MM-dd}: quote={q.Spread * 10000:F6} bp repriced={q.Instrument.Value(curve, discount).ParSpread * 10000:F6} bp");
var trade = new CreditDefaultSwap(step, settlement, new DateOnly(2029, 9, 20), 0.01, 1_000_000);
var value = trade.Value(curve, discount);
Console.WriteLine($"Premium={value.PremiumLeg:F6}; protection={value.ProtectionLeg:F6}; accrued rebate={value.AccruedPremium:F6}");
Console.WriteLine($"Clean NPV={value.Npv:F6}; par spread={value.ParSpread * 10000:F6} bp");
Console.WriteLine($"Parallel quote CS01={inputs.QuoteCs01(trade):F6} currency/bp");
for (int i = 0; i < inputs.Quotes.Count; i++)
    Console.WriteLine($"{maturities[i]:yyyy-MM-dd} quote CS01={inputs.QuoteCs01(trade, i):F6} currency/bp");
