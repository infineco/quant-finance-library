using System;
using System.Collections.Generic;
using System.Linq;

namespace InFine.QuantFinance.Market;

/// <summary>A bootstrap instrument and its labelled market rate in decimal units (0.025 means 2.50%).</summary>
public sealed record RateQuote(string Label, ICurveInstrument Instrument, double Rate);

/// <summary>
/// Inputs for rebuilding a discount or forecast curve. The quote sequence is copied in reporting order.
/// Instruments, day counter and interpolation are retained by reference and must remain stable.
/// </summary>
public sealed class QuoteCurve
{
    /// <summary>Defines a curve with one rate per pillar and a unique label per quote within the curve.</summary>
    public QuoteCurve(string label, IDayCounter dayCounter, CurveInterpolation interpolation, IEnumerable<RateQuote> quotes)
    {
        ArgumentNullException.ThrowIfNull(dayCounter);
        ArgumentNullException.ThrowIfNull(interpolation);
        ArgumentNullException.ThrowIfNull(quotes);
        Label = label;
        DayCounter = dayCounter;
        Interpolation = interpolation;
        Quotes = Array.AsReadOnly(quotes.ToArray());
        CheckLabels([label], "curve");
        CheckLabels(Quotes.Select(q => q?.Label), $"quote on '{label}'");
        foreach (var quote in Quotes)
        {
            ArgumentNullException.ThrowIfNull(quote.Instrument);
            if (!double.IsFinite(quote.Rate))
                throw new ArgumentException($"Non-finite rate for '{label}' / '{quote.Label}'.", nameof(quotes));
        }
    }

    /// <summary>Unique curve name in the report.</summary>
    public string Label { get; }

    /// <summary>Time basis for the entire curve.</summary>
    public IDayCounter DayCounter { get; }

    /// <summary>Interpolation used in every scenario.</summary>
    public CurveInterpolation Interpolation { get; }

    /// <summary>Unshifted inputs in reporting order.</summary>
    public IReadOnlyList<RateQuote> Quotes { get; }

    internal static void CheckLabels(IEnumerable<string?> labels, string kind)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var label in labels)
        {
            if (string.IsNullOrWhiteSpace(label) || label != label.Trim() || !seen.Add(label))
                throw new ArgumentException($"Invalid or duplicate {kind} label '{label}'.");
        }
        if (seen.Count == 0) throw new ArgumentException($"Expected at least one {kind}.");
    }

    /// <summary>Bootstraps the unshifted inputs, optionally using an exogenous discount curve.</summary>
    public BootstrapResult Bootstrap(DateOnly date, IYieldCurve? discount = null) => Rebuild(date, discount, null, 0);

    internal BootstrapResult Rebuild(DateOnly date, IYieldCurve? discount, string? quoteLabel, double shift)
    {
        var builder = new PiecewiseYieldCurveBuilder(date, DayCounter).WithInterpolation(Interpolation);
        if (discount != null) builder.WithDiscountCurve(discount);
        foreach (var q in Quotes)
            builder.Add(q.Instrument, q.Rate + (quoteLabel == null || q.Label == quoteLabel ? shift : 0));
        return builder.Bootstrap();
    }
}
