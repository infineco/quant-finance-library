using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market;

/// <summary>Monthly forecasts calibrated using information available on ValuationDate only.</summary>
public interface IInflationProjection
{
    DateOnly ValuationDate { get; }
    /// <summary>Positive index level for a first-of-month date, not an annual inflation rate.</summary>
    double MonthlyIndex(DateOnly month);
}

/// <summary>Interpolation between monthly index levels.</summary>
public enum InflationInterpolation { Flat, Linear }

/// <summary>
/// Monthly history with a publication calendar. Values published on the valuation date are known.
/// Future history entries are ignored; missing published entries throw instead of being forecast.
/// The publication calendar and projection must themselves be point-in-time inputs (no revised history).
/// </summary>
public sealed class InflationIndex
{
    private readonly Dictionary<DateOnly, double> _history;
    private readonly Func<DateOnly, DateOnly> _publicationDate;

    public InflationIndex(IReadOnlyDictionary<DateOnly, double> history, Func<DateOnly, DateOnly> publicationDate)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(publicationDate);
        _history = new Dictionary<DateOnly, double>();
        foreach (var item in history)
        {
            if (item.Key.Day != 1) throw new ArgumentException("History keys must be first-of-month dates.", nameof(history));
            Positive(item.Value);
            _history.Add(item.Key, item.Value);
        }
        _publicationDate = publicationDate;
    }

    public double MonthlyIndex(DateOnly month, DateOnly valuationDate, IInflationProjection projection)
    {
        if (month.Day != 1) throw new ArgumentException("Expected a first-of-month date.", nameof(month));
        if (_publicationDate(month) <= valuationDate)
        {
            if (!_history.TryGetValue(month, out var fixing))
                throw new InvalidOperationException($"Missing published inflation fixing for {month:yyyy-MM} at {valuationDate:yyyy-MM-dd}.");
            return fixing;
        }
        ArgumentNullException.ThrowIfNull(projection);
        if (projection.ValuationDate != valuationDate)
            throw new ArgumentException("Projection valuation date must match the requested valuation date.", nameof(projection));
        return Positive(projection.MonthlyIndex(month));
    }

    /// <summary>
    /// Shift observationDate by -lagMonths (DateOnly month-end clipping), then interpolate with
    /// weight (lagged day - 1) / days in lagged month. Flat uses only that month's level.
    /// </summary>
    public double Observe(DateOnly observationDate, int lagMonths, InflationInterpolation interpolation,
        DateOnly valuationDate, IInflationProjection projection)
    {
        if (lagMonths < 0) throw new ArgumentOutOfRangeException(nameof(lagMonths));
        if (!Enum.IsDefined(interpolation)) throw new ArgumentOutOfRangeException(nameof(interpolation));
        var date = observationDate.AddMonths(-lagMonths);
        var month = new DateOnly(date.Year, date.Month, 1);
        var left = MonthlyIndex(month, valuationDate, projection);
        if (interpolation == InflationInterpolation.Flat || date.Day == 1) return left;
        var weight = (date.Day - 1.0) / DateTime.DaysInMonth(date.Year, date.Month);
        return left + weight * (MonthlyIndex(month.AddMonths(1), valuationDate, projection) - left);
    }

    private static double Positive(double value)
    {
        if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value), "Index levels must be finite and positive.");
        return value;
    }
}
