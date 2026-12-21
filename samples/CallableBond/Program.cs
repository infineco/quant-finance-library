using System;
using System.Linq;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;

var start = new DateOnly(2025, 1, 15);
var curve = new FlatForward(start, 0.04, DayCounter.Actual365Fixed);
Console.WriteLine("max step | zero callable | coupon callable | coupon puttable | multi-call");
foreach (double step in new[] { 0.25, 0.1, 0.05, 0.025, 0.0125 })
{
    var zero = new FixedRateBond(start, start.AddYears(5), 0, Frequency.Annual,
        paymentConvention: BusinessDayConvention.Unadjusted);
    var coupon = new FixedRateBond(start, start.AddYears(5), 0.05, Frequency.Annual,
        paymentConvention: BusinessDayConvention.Unadjusted);
    double Price(FixedRateBond bond, BondExercise[] rights) =>
        new CallableFixedRateBond(bond, rights).Price(curve, 0.03, 0.01, step).DirtyPrice;
    var z = Price(zero, new[] { new BondExercise(start.AddYears(2), 90, BondExerciseType.Call) });
    var c = Price(coupon, new[] { new BondExercise(start.AddYears(4), 100, BondExerciseType.Call) });
    var p = Price(coupon, new[] { new BondExercise(start.AddYears(4), 100, BondExerciseType.Put) });
    var m = Price(coupon, Enumerable.Range(1, 4).Select(y => new BondExercise(start.AddYears(y), 100, BondExerciseType.Call)).ToArray());
    Console.WriteLine($"{step:F4} | {z:F9} | {c:F9} | {p:F9} | {m:F9}");
}
