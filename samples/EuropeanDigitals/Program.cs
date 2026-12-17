using System;
using InFine.QuantFinance.ClosedForm;

const double spot = 100, strike = 105, maturity = 0.75;
const double rate = -0.01, yieldRate = 0.02, volatility = 0.25, payout = 10;

foreach (var type in new[] { OptionType.Call, OptionType.Put })
{
    double cash = EuropeanDigital.CashOrNothing(type, spot, strike, maturity, rate, yieldRate, volatility, payout);
    double asset = EuropeanDigital.AssetOrNothing(type, spot, strike, maturity, rate, yieldRate, volatility);
    double vanilla = (int)type * (asset - strike * cash / payout);
    Console.WriteLine($"{type}: cash = {cash:F8}, asset = {asset:F8}, replicated vanilla = {vanilla:F8}");
}
