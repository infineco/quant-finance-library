using System;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Volatility;

var today = new DateOnly(2026, 1, 2);
var dates = new FxDateConventions(TargetCalendar.Instance);
var market = new FxMarket(new FxPair("EUR", "USD"), 1.10, dates.SpotDate(today),
    new FlatForward(today, 0.045, DayCounter.Actual365Fixed),
    new FlatForward(today, 0.025, DayCounter.Actual365Fixed));
var expiry = new DateOnly(2027, 1, 4);
var option = new FxVanilla(market, expiry, dates.SpotDate(expiry));
var smile = FxSmile.Calibrate(option, 0.12, new FxWingQuote(0.25, -0.01, 0.008), new FxWingQuote(0.10, -0.015, 0.02));
Console.WriteLine($"{market.Pair} spot date={market.SpotDate:yyyy-MM-dd}, expiry={expiry:yyyy-MM-dd}, delivery={option.Delivery:yyyy-MM-dd}");
Console.WriteLine($"Forward={option.Forward:F10}, points={market.ForwardPoints(option.Delivery):F10}");
Console.WriteLine($"Fair-forward PV={market.ForwardValue(option.Delivery, option.Forward, 1e6):G8}");
for (var i = 0; i < smile.Strikes.Count; i++)
    Console.WriteLine($"K={smile.Strikes[i]:F10}, vol={smile.Volatilities[i]:F10}");
var price = option.Price(1.12, smile.Volatility(1.12), OptionType.Call, 1e6);
Console.WriteLine($"EUR 1m call K=1.12, USD premium PV={price:F6}");
Console.WriteLine($"Calibration iterations={smile.Iterations}");
foreach (var error in smile.Errors)
    Console.WriteLine($"Delta={error.Delta:F2}, RR error={error.RiskReversalError:G5}, strangle PV error={error.StranglePriceError:G5}");
