using System;
using System.Globalization;
using System.Linq;
using InFine.QuantFinance.ClosedForm;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
double D(double t) => Math.Exp(-0.03 * t);
var resets = new[] { 1.0, 2.0, 3.0, 4.0 };
var payments = new[] { 2.0, 3.0, 4.0, 5.0 };
var accruals = new[] { 1.0, 1.0, 1.0, 1.0 };
var model = new HullWhite(0.1, 0.01, D, _ => 0.03);
Console.WriteLine("steps/year,european-payer,jamshidian,bermudan-payer,bermudan-receiver");
foreach (int steps in new[] { 10, 20, 40, 80, 160, 320 })
{
    var tree = new HullWhiteTree(0.1, 0.01, D, resets.Concat(payments).ToArray(), 1.0 / steps);
    double Price(SwaptionType type, double[] exercise) => HullWhiteTreeSwaption.Price(tree, type, resets, payments, accruals, exercise, 0.03);
    Console.WriteLine($"{steps},{Price(SwaptionType.Payer, new[] { 1.0 }):F10},{model.Swaption(SwaptionType.Payer, 1, payments, accruals, 0.03):F10},{Price(SwaptionType.Payer, resets):F10},{Price(SwaptionType.Receiver, resets):F10}");
}
