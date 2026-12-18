using System;
using System.Linq;
using Xunit;

namespace InFine.QuantFinance.Excel.Core.Tests;

[Collection("QuantFunctions")]
public class SwapCashFlowFunctionTests
{
    private readonly QuantFunctions _qf = new(new ObjectCache());
    private static readonly double Start = T.Serial(2025, 1, 15);
    private static readonly double End = T.Serial(2026, 1, 15);
    private const double Notional = 10_000_000;
    private readonly string _discount;

    public SwapCashFlowFunctionTests()
    {
        _discount = T.Text(_qf.CurveFlat("ReportDiscount", Start, 0.02, "ACT/365F"));
    }

    [Fact]
    public void WorkbookExampleMapsEveryColumnAndKeepsNumericCells()
    {
        var forecast = T.Text(_qf.CurveFlat("ReportForecast", Start, 0.03, "ACT/365F"));
        var table = T.Array(_qf.SwapCashFlows(_discount, Start, End, 0.025, Notional, "PAYER", forecast, 0.001));
        string[] headers = ["ValuationDate", "Direction", "Leg", "AccrualStart", "AccrualEnd", "YearFraction",
            "PaymentDate", "Rate", "SignedAmount", "DiscountFactor", "PresentValue"];
        Assert.Equal(4, table.GetLength(0));
        Assert.Equal(headers.Length, table.GetLength(1));
        for (int j = 0; j < headers.Length; j++) Assert.Equal(headers[j], table[0, j]);

        double mid = T.Serial(2025, 7, 15);
        for (int i = 1; i <= 3; i++)
        {
            double from = i == 3 ? mid : Start;
            double to = i == 2 ? mid : End;
            double fraction = i == 1 ? 1.0 : (to - from) / 360.0;
            // Flat continuous curves give closed-form growth and discounting, independent of the report.
            double rate = i == 1 ? 0.025 : (Math.Exp(0.03 * (to - from) / 365) - 1) / fraction + 0.001;
            double amount = i == 1 ? -250_000 : Notional * fraction * rate;
            double df = Math.Exp(-0.02 * (to - Start) / 365);
            Assert.Equal(Start, table[i, 0]);
            Assert.Equal("Payer", table[i, 1]);
            Assert.Equal(i == 1 ? "Fixed" : "Floating", table[i, 2]);
            Assert.Equal(from, table[i, 3]);
            Assert.Equal(to, table[i, 4]);
            Assert.Equal(fraction, table[i, 5]);
            Assert.Equal(to, table[i, 6]);
            // Allow last-bit differences in exponentiation and ratios, and one cent per EUR 10m for cash.
            Assert.Equal(rate, T.Num(table[i, 7]), 1e-14);
            Assert.Equal(amount, T.Num(table[i, 8]), 0.01);
            Assert.Equal(df, T.Num(table[i, 9]), 1e-14);
            Assert.Equal(amount * df, T.Num(table[i, 10]), 0.01);
        }
        Assert.Equal(62_703.35, Enumerable.Range(1, 3).Sum(i => T.Num(table[i, 10])), 0.01);
    }

    [Fact]
    public void ReceiverDefaultsToOneCurveAndNoSpread()
    {
        var table = T.Array(_qf.SwapCashFlows(_discount, Start, End, 0.025, Notional, "receiver"));
        Assert.Equal("Receiver", table[1, 1]);
        Assert.Equal(250_000.0, table[1, 8]);
        // The single-curve floating PV telescopes to N * (1 - DF). Allow one cent on EUR 10m.
        Assert.Equal(-Notional * (1 - Math.Exp(-0.02)), T.Num(table[2, 10]) + T.Num(table[3, 10]), 0.01);
    }

    [Fact]
    public void BadHandlesDatesAndTradeTermsReturnWorksheetErrors()
    {
        Assert.Equal(XlError.Value, _qf.SwapCashFlows("bad", Start, End, 0.025, Notional, "Payer"));
        Assert.Equal(XlError.Ref, _qf.SwapCashFlows(_discount, Start, End, 0.025, Notional, "Payer", "QF.Curve:Absent#1"));
        Assert.Equal(XlError.Value, _qf.SwapCashFlows(_discount, "bad", End, 0.025, Notional, "Payer"));
        Assert.Equal(XlError.Num, _qf.SwapCashFlows(_discount, End, Start, 0.025, Notional, "Payer"));
        Assert.Equal(XlError.Num, _qf.SwapCashFlows(_discount, Start - 1, End, 0.025, Notional, "Payer"));
        Assert.Equal(XlError.Value, _qf.SwapCashFlows(_discount, Start, End, 0.025, Notional, "BUY"));
        Assert.Equal(XlError.Num, _qf.SwapCashFlows(_discount, Start, End, 0.025, -1, "Payer"));
        Assert.Equal(XlError.Num, _qf.SwapCashFlows(_discount, Start, End, double.NaN, Notional, "Payer"));
        Assert.Equal(XlError.NA, _qf.SwapCashFlows(_discount, Start, End, 0.025, Notional, "Payer", null, XlError.NA));
        Assert.Contains("QF.SWAP.CASHFLOWS", T.Text(_qf.LastError()));
    }
}
