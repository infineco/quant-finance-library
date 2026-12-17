using System;
using System.Collections.Generic;
using System.Linq;

namespace InFine.QuantFinance.Market;

/// <summary>A labelled trade with a forecast curve name and a pure NPV function of (discount, forecast).</summary>
public sealed record QuoteRiskTrade(string Label, string ForecastCurve, Func<IYieldCurve, IYieldCurve, double> Npv);

/// <summary>Signed amounts by trade label and their sum in one reporting currency.</summary>
public sealed record QuoteRiskValues(IReadOnlyDictionary<string, double> ByTrade)
{
    /// <summary>Sum across trades.</summary>
    public double Portfolio => ByTrade.Values.Sum();
}

/// <summary>Signed currency per bp for one market input, identified by curve and quote label together.</summary>
public sealed record QuoteBucket(string Curve, string Quote, QuoteRiskValues Dv01);

/// <summary>
/// One actual bootstrap. BumpedCurve and BumpedQuote are null for the base (ShiftBp = 0)
/// and simultaneous bumps (ShiftBp = +1 or -1). MaxRepricingError is in decimal rate units.
/// </summary>
public sealed record QuoteCalibration(string? BumpedCurve, string? BumpedQuote, int ShiftBp,
    string RebuiltCurve, int Passes, double MaxRepricingError);

/// <summary>
/// Host-side market-quote risk for one discount curve and its directly dependent forecast curves.
/// Each DV01 is (NPV at +1 bp minus NPV at -1 bp) / 2, in currency per bp.
/// </summary>
/// <param name="BaseNpv">Unshifted trade and portfolio values.</param>
/// <param name="Buckets">One row per quote, discount first, then forecasts, in input order.</param>
/// <param name="ByCurve">Sum of buckets for each curve.</param>
/// <param name="Total">Sum of buckets across all curves.</param>
/// <param name="Simultaneous">Independent central difference shifting all quotes together.</param>
/// <param name="Calibrations">Diagnostics for the base and each rebuilt scenario curve.</param>
public sealed record QuoteRiskReport(QuoteRiskValues BaseNpv, IReadOnlyList<QuoteBucket> Buckets,
    IReadOnlyDictionary<string, QuoteRiskValues> ByCurve, QuoteRiskValues Total, QuoteRiskValues Simultaneous,
    IReadOnlyList<QuoteCalibration> Calibrations)
{
    /// <summary>
    /// Rebuilds the affected curves once per scenario and prices every trade on that shared set.
    /// Use the discount label as a trade's forecast label for single-curve pricing.
    /// All trades must return values in the same currency.
    /// </summary>
    /// <exception cref="ArgumentException">Empty, padded or duplicate labels, or an unknown forecast curve.</exception>
    /// <exception cref="InvalidOperationException">Calibration or valuation failed. The message identifies the scenario.</exception>
    public static QuoteRiskReport Calculate(DateOnly date, QuoteCurve discount, IEnumerable<QuoteCurve> forecasts,
        IEnumerable<QuoteRiskTrade> trades)
    {
        ArgumentNullException.ThrowIfNull(discount);
        var curves = forecasts.Prepend(discount).ToArray();
        var book = trades.ToArray();
        QuoteCurve.CheckLabels(curves.Select(c => c?.Label), "curve");
        QuoteCurve.CheckLabels(book.Select(t => t?.Label), "trade");
        foreach (var trade in book)
        {
            ArgumentNullException.ThrowIfNull(trade.Npv);
            if (!curves.Any(c => c.Label == trade.ForecastCurve))
                throw new ArgumentException($"Unknown forecast curve '{trade.ForecastCurve}' for '{trade.Label}'.", nameof(trades));
        }

        var diagnostics = new List<QuoteCalibration>();
        var baseCurves = BuildCurves(date, curves, diagnostics, default);
        var baseNpv = Price(book, baseCurves, discount.Label, "base");

        QuoteRiskValues Value(string? curve, string? quote, int bp)
        {
            var shock = new Shock(curve, quote, bp);
            var market = BuildCurves(date, curves, diagnostics, shock, baseCurves);
            return Price(book, market, discount.Label, shock.ToString());
        }

        QuoteRiskValues AcrossTrades(Func<string, double> amount) =>
            new(book.ToDictionary(t => t.Label, t => amount(t.Label)).AsReadOnly());

        QuoteRiskValues Central(string? curve, string? quote)
        {
            var up = Value(curve, quote, 1);
            var down = Value(curve, quote, -1);
            return AcrossTrades(t => (up.ByTrade[t] - down.ByTrade[t]) / 2);
        }

        var buckets = new List<QuoteBucket>();
        var byCurve = new Dictionary<string, QuoteRiskValues>();
        foreach (var curve in curves)
        {
            var rows = curve.Quotes.Select(q => new QuoteBucket(curve.Label, q.Label, Central(curve.Label, q.Label))).ToArray();
            buckets.AddRange(rows);
            byCurve.Add(curve.Label, AcrossTrades(t => rows.Sum(r => r.Dv01.ByTrade[t])));
        }
        var total = AcrossTrades(t => byCurve.Values.Sum(v => v.ByTrade[t]));
        var simultaneous = Central(null, null);
        return new(baseNpv, buckets.AsReadOnly(), byCurve.AsReadOnly(), total, simultaneous, diagnostics.AsReadOnly());
    }

    private readonly record struct Shock(string? Curve, string? Quote, int Bp)
    {
        public override string ToString()
        {
            if (Bp == 0) return "base";
            var target = Curve == null ? "all quotes" : $"'{Curve}' / '{Quote}'";
            return $"{target} {Bp:+0;-0} bp";
        }
    }

    private static Dictionary<string, IYieldCurve> BuildCurves(DateOnly date, QuoteCurve[] curves,
        List<QuoteCalibration> diagnostics, Shock shock, Dictionary<string, IYieldCurve>? baseCurves = null)
    {
        var discount = curves[0];
        var market = baseCurves == null ? new Dictionary<string, IYieldCurve>() : new Dictionary<string, IYieldCurve>(baseCurves);
        foreach (var curve in curves)
        {
            // A discount shock changes every forecast calibration, even with unchanged forecast quotes.
            var shiftInputs = shock.Curve == null || shock.Curve == curve.Label;
            if (!shiftInputs && shock.Curve != discount.Label) continue;
            try
            {
                var discountCurve = curve == discount ? null : market[discount.Label];
                var result = curve.Rebuild(date, discountCurve, shock.Quote, shiftInputs ? shock.Bp * 1e-4 : 0);
                if (!double.IsFinite(result.MaxRepricingError))
                    throw new InvalidOperationException("Non-finite repricing error.");
                market[curve.Label] = result.Curve;
                diagnostics.Add(new(shock.Curve, shock.Quote, shock.Bp, curve.Label, result.Passes, result.MaxRepricingError));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to calibrate '{curve.Label}' in scenario {shock}.", ex);
            }
        }
        return market;
    }

    private static QuoteRiskValues Price(QuoteRiskTrade[] book, Dictionary<string, IYieldCurve> market, string discount, string scenario)
    {
        var values = new Dictionary<string, double>();
        foreach (var trade in book)
        {
            try
            {
                var npv = trade.Npv(market[discount], market[trade.ForecastCurve]);
                if (!double.IsFinite(npv)) throw new InvalidOperationException("Non-finite NPV.");
                values.Add(trade.Label, npv);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to price '{trade.Label}' in scenario {scenario}.", ex);
            }
        }
        return new(values.AsReadOnly());
    }
}
