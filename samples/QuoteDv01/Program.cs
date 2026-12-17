using System;
using System.Linq;
using InFine.QuantFinance.Market;
using static InFine.QuantFinance.Samples.EurQuoteRiskFixture;

var four = Trade("4Y");
var five = Trade("5Y");
var report = QuoteRiskReport.Calculate(Date, Discount, [Forecast],
    [new("4Y", Forecast.Label, four.Npv), new("5Y", Forecast.Label, five.Npv)]);

Console.WriteLine($"{Date:yyyy-MM-dd}   EUR 10m per payer, 2.50% fixed vs Euribor 6M");
Console.WriteLine($"{"EUR or EUR/bp",-28} {"4Y",14} {"5Y",14} {"Portfolio",14}");
Print("Base NPV", report.BaseNpv);
foreach (var bucket in report.Buckets)
    Print($"{bucket.Curve} {bucket.Quote}", bucket.Dv01);
foreach (var (curve, values) in report.ByCurve)
    Print(curve + " total", values);
Print("Bucket sum", report.Total);
Print("Simultaneous quote bump", report.Simultaneous);

var discount = Discount.Bootstrap(Date).Curve;
var forecast = Forecast.Bootstrap(Date, discount).Curve;
Console.WriteLine($"Parallel zero DV01 (EUR/bp)  {four.Dv01(discount, forecast),14:F6} {five.Dv01(discount, forecast),14:F6}");
Console.WriteLine($"{report.Calibrations.Count} bootstraps, max absolute rate error {report.Calibrations.Max(c => c.MaxRepricingError):E3}");

static void Print(string label, QuoteRiskValues values) =>
    Console.WriteLine($"{label,-28} {values.ByTrade["4Y"],14:F6} {values.ByTrade["5Y"],14:F6} {values.Portfolio,14:F6}");
