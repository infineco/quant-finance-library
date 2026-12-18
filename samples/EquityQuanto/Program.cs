using System;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.Volatility;

var today = new DateOnly(2026, 1, 1);
var model = new EquityQuanto(new FxPair("USD", "EUR"), FxCurrency.Quote,
    new FlatForward(today, .04, DayCounter.Actual365Fixed),
    new FlatForward(today, .025, DayCounter.Actual365Fixed),
    equitySpot: 100, dividendYield: .01, equityVolatility: .23,
    fxVolatility: .14, correlation: .45, conversionRate: 1.12);
Console.WriteLine($"Adjusted forward (USD): {model.AdjustedForward(1.5):F10}");
Console.WriteLine("contract,PV_EUR,equity_delta,FX_vol_sensitivity,correlation_sensitivity");
foreach (var (name, value) in new[] { ("forward", model.Forward(105, 1.5)),
    ("call", model.Option(OptionType.Call, 105, 1.5)), ("put", model.Option(OptionType.Put, 105, 1.5)) })
    Console.WriteLine($"{name},{value.Price:F10},{value.EquityDelta:F10},{value.FxVolatilitySensitivity:F10},{value.CorrelationSensitivity:F10}");
