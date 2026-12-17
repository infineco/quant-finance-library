using System;
using System.Collections.Generic;
using System.Linq;

namespace InFine.QuantFinance.Market;

/// <summary>Clean par spread in decimal units, with the full dated calibration contract.</summary>
public sealed record CdsQuote(CreditDefaultSwap Instrument, double Spread);

/// <summary>Immutable calibration inputs retained for quote bumps; discounting is held fixed for CS01.</summary>
public sealed class CdsQuoteCurve
{
    public IReadOnlyList<CdsQuote> Quotes { get; }
    public IYieldCurve Discount { get; }

    public CdsQuoteCurve(IYieldCurve discount, IEnumerable<CdsQuote> quotes)
    {
        ArgumentNullException.ThrowIfNull(discount);
        ArgumentNullException.ThrowIfNull(quotes);
        Discount = discount;
        Quotes = Array.AsReadOnly(quotes.ToArray());
        if (Quotes.Count == 0) throw new ArgumentException("Supply at least one quote.", nameof(quotes));
        for (int i = 0; i < Quotes.Count; i++)
        {
            var q = Quotes[i];
            if (q?.Instrument == null) throw new ArgumentException("Null calibration contract.", nameof(quotes));
            if (!double.IsFinite(q.Spread) || q.Spread < 0 || q.Instrument.StepInDate < discount.ReferenceDate ||
                (i > 0 && q.Instrument.Maturity <= Quotes[i - 1].Instrument.Maturity))
                throw new ArgumentException($"Invalid quote or maturity order at {q.Instrument.Maturity:yyyy-MM-dd}.", nameof(quotes));
        }
    }

    /// <summary>Sequential non-negative hazard bootstrap; spread residual tolerance is 1e-12 (decimal).</summary>
    public SurvivalCurve Bootstrap() => Rebuild(-1, 0);

    private SurvivalCurve Rebuild(int bucket, double shift)
    {
        var dates = new List<DateOnly>();
        var hazards = new List<double>();
        for (int i = 0; i < Quotes.Count; i++)
        {
            var quote = Quotes[i];
            double spread = quote.Spread + (bucket < 0 || i == bucket ? shift : 0);
            dates.Add(quote.Instrument.Maturity);
            hazards.Add(0);
            try
            {
                if (spread < 0) throw new InvalidOperationException("Bumped spread is negative.");
                double Residual(double h)
                {
                    hazards[^1] = h;
                    return quote.Instrument.Value(new SurvivalCurve(Discount.ReferenceDate, dates, hazards), Discount).ParSpread - spread;
                }
                double lo = 0, hi = 0.01, flo = Residual(lo);
                if (flo > 1e-12) throw new InvalidOperationException("A negative segment hazard would be required.");
                if (Math.Abs(flo) <= 1e-12) { hazards[^1] = 0; continue; }
                while (Residual(hi) < 0 && hi < 100) hi = Math.Min(100, hi * 2);
                if (Residual(hi) < 0) throw new InvalidOperationException("No root below the hazard bound 100/year.");
                bool converged = false;
                for (int iteration = 0; iteration < 100; iteration++)
                {
                    double mid = (lo + hi) / 2, residual = Residual(mid);
                    if (Math.Abs(residual) <= 1e-12) { converged = true; break; }
                    if (residual > 0) hi = mid; else lo = mid;
                }
                if (!converged) throw new InvalidOperationException("Spread solver did not converge.");
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidOperationException($"CDS bootstrap failed at maturity {quote.Instrument.Maturity:yyyy-MM-dd}: {ex.Message}", ex);
            }
        }
        return new SurvivalCurve(Discount.ReferenceDate, dates, hazards);
    }

    /// <summary>
    /// Central quote sensitivity in currency per +1 bp, rebuilding both curves. Null bucket bumps all quotes;
    /// a zero-based bucket bumps one maturity. Negative or infeasible bumped quotes fail explicitly.
    /// This is not a hazard shift or interest-rate DV01.
    /// </summary>
    public double QuoteCs01(CreditDefaultSwap trade, int? bucket = null, double bump = 0.0001)
    {
        ArgumentNullException.ThrowIfNull(trade);
        if (!double.IsFinite(bump) || bump <= 0) throw new ArgumentOutOfRangeException(nameof(bump));
        if (bucket is < 0 || bucket >= Quotes.Count) throw new ArgumentOutOfRangeException(nameof(bucket));
        int index = bucket ?? -1;
        return (trade.Value(Rebuild(index, bump), Discount).Npv - trade.Value(Rebuild(index, -bump), Discount).Npv) * 0.0001 / (2 * bump);
    }
}
