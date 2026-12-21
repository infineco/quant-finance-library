using System;
using System.Collections.Generic;
using System.Linq;

namespace InFine.QuantFinance.Market;

/// <summary>Non-negative piecewise constant hazards on Actual/365 Fixed time; the last hazard extrapolates.</summary>
public sealed class SurvivalCurve
{
    public DateOnly ReferenceDate { get; }
    public IReadOnlyList<DateOnly> Maturities { get; }
    public IReadOnlyList<double> Hazards { get; }

    public SurvivalCurve(DateOnly referenceDate, IEnumerable<DateOnly> maturities, IEnumerable<double> hazards)
    {
        ArgumentNullException.ThrowIfNull(maturities);
        ArgumentNullException.ThrowIfNull(hazards);
        ReferenceDate = referenceDate;
        Maturities = Array.AsReadOnly(maturities.ToArray());
        Hazards = Array.AsReadOnly(hazards.ToArray());
        if (Maturities.Count == 0 || Maturities.Count != Hazards.Count)
            throw new ArgumentException("Supply equal, non-empty maturity and hazard arrays.");
        for (int i = 0; i < Maturities.Count; i++)
            if (Maturities[i] <= (i == 0 ? referenceDate : Maturities[i - 1]) ||
                !double.IsFinite(Hazards[i]) || Hazards[i] < 0)
                throw new ArgumentException($"Invalid hazard or non-increasing maturity {Maturities[i]:yyyy-MM-dd}.");
    }

    public double SurvivalProbability(DateOnly date) => SurvivalProbability((date.DayNumber - ReferenceDate.DayNumber) / 365.0);

    public double SurvivalProbability(double time)
    {
        if (!double.IsFinite(time) || time < 0) throw new ArgumentOutOfRangeException(nameof(time));
        double start = 0, integral = 0;
        for (int i = 0; i < Hazards.Count; i++)
        {
            double end = i == Hazards.Count - 1 ? time : Math.Min(time, (Maturities[i].DayNumber - ReferenceDate.DayNumber) / 365.0);
            integral += Hazards[i] * (end - start);
            if (end >= time) break;
            start = end;
        }
        return Math.Exp(-integral);
    }

    internal double Hazard(DateOnly date)
    {
        for (int i = 0; i < Maturities.Count - 1; i++)
            if (date < Maturities[i]) return Hazards[i];
        return Hazards[^1];
    }
}
