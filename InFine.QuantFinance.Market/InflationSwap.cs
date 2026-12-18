using System;
using System.Collections.Generic;
using System.Linq;

namespace InFine.QuantFinance.Market;

public enum InflationSwapType { ZeroCoupon, YearOnYear }

/// <summary>Unsigned contractual amounts and discounted values, including notional.</summary>
public sealed record InflationSwapCashFlow(DateOnly PaymentDate, double StartIndex, double EndIndex,
    double FixedAmount, double InflationAmount, double DiscountFactor)
{
    public double FixedPresentValue => FixedAmount * DiscountFactor;
    public double InflationPresentValue => InflationAmount * DiscountFactor;
}

/// <summary>
/// Deterministic inflation swap, without convexity adjustment or principal exchange.
/// Observations and accruals use unadjusted schedule dates; payments use adjusted ends.
/// Zero-coupon requires one period; year-on-year uses consecutive period index ratios.
/// Payments before valuation are excluded; payments on valuation are included.
/// </summary>
public sealed class InflationSwap
{
    private readonly AccrualPeriod[] _periods;
    public InflationSwapType Type { get; }
    public double FixedRate { get; }
    public double Notional { get; }
    public SwapDirection Direction { get; }
    public int ObservationLagMonths { get; }
    public InflationInterpolation Interpolation { get; }

    public InflationSwap(Schedule schedule, IDayCounter fixedDayCounter, InflationSwapType type,
        double fixedRate, double notional = 1, SwapDirection direction = SwapDirection.Payer,
        int observationLagMonths = 3, InflationInterpolation interpolation = InflationInterpolation.Linear)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(fixedDayCounter);
        if (!Enum.IsDefined(type)) throw new ArgumentOutOfRangeException(nameof(type));
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        if (!Enum.IsDefined(interpolation)) throw new ArgumentOutOfRangeException(nameof(interpolation));
        if (!double.IsFinite(fixedRate) || (type == InflationSwapType.ZeroCoupon && fixedRate <= -1))
            throw new ArgumentOutOfRangeException(nameof(fixedRate));
        if (!double.IsFinite(notional) || notional <= 0) throw new ArgumentOutOfRangeException(nameof(notional));
        if (observationLagMonths < 0) throw new ArgumentOutOfRangeException(nameof(observationLagMonths));
        _periods = schedule.GetAccrualPeriods(fixedDayCounter, false).ToArray();
        if (_periods.Length == 0 || (type == InflationSwapType.ZeroCoupon && _periods.Length != 1))
            throw new ArgumentException("Zero-coupon swaps require a single-period schedule.", nameof(schedule));
        if (_periods.Any(p => !double.IsFinite(p.YearFraction) || p.YearFraction <= 0))
            throw new ArgumentException("Accrual fractions must be finite and positive.", nameof(fixedDayCounter));
        Type = type;
        FixedRate = fixedRate;
        Notional = notional;
        Direction = direction;
        ObservationLagMonths = observationLagMonths;
        Interpolation = interpolation;
    }

    /// <summary>Nominal curve reference date is also the fixing/projection valuation date.</summary>
    public IReadOnlyList<InflationSwapCashFlow> CashFlows(IYieldCurve discountCurve, InflationIndex index, IInflationProjection projection)
    {
        ArgumentNullException.ThrowIfNull(discountCurve);
        ArgumentNullException.ThrowIfNull(index);
        var flows = new List<InflationSwapCashFlow>();
        foreach (var p in _periods)
        {
            if (p.End < discountCurve.ReferenceDate) continue;
            double Observe(DateOnly date) => index.Observe(date, ObservationLagMonths, Interpolation, discountCurve.ReferenceDate, projection);
            var start = Observe(p.UnadjustedStart);
            var end = Observe(p.UnadjustedEnd);
            var fixedGrowth = Type == InflationSwapType.ZeroCoupon ? Math.Pow(1 + FixedRate, p.YearFraction) - 1 : FixedRate * p.YearFraction;
            flows.Add(new InflationSwapCashFlow(p.End, start, end, Notional * fixedGrowth,
                Notional * (end / start - 1), discountCurve.DiscountFactor(p.End)));
        }
        return flows.AsReadOnly();
    }

    public double FixedLegPresentValue(IYieldCurve curve) => _periods.Where(p => p.End >= curve.ReferenceDate)
        .Sum(p => Notional * (Type == InflationSwapType.ZeroCoupon ? Math.Pow(1 + FixedRate, p.YearFraction) - 1 : FixedRate * p.YearFraction) * curve.DiscountFactor(p.End));

    public double InflationLegPresentValue(IYieldCurve curve, InflationIndex index, IInflationProjection projection) =>
        CashFlows(curve, index, projection).Sum(f => f.InflationPresentValue);

    public double Npv(IYieldCurve curve, InflationIndex index, IInflationProjection projection) =>
        (Direction == SwapDirection.Payer ? 1 : -1) * CashFlows(curve, index, projection).Sum(f => f.InflationPresentValue - f.FixedPresentValue);

    /// <summary>Par fixed rate; undefined for a swap with no remaining payments.</summary>
    public double ParRate(IYieldCurve curve, InflationIndex index, IInflationProjection projection)
    {
        var flows = CashFlows(curve, index, projection);
        if (flows.Count == 0) throw new InvalidOperationException("No remaining payments.");
        if (Type == InflationSwapType.ZeroCoupon)
            return Math.Pow(flows[0].EndIndex / flows[0].StartIndex, 1 / _periods[0].YearFraction) - 1;
        var annuity = _periods.Where(p => p.End >= curve.ReferenceDate).Sum(p => p.YearFraction * curve.DiscountFactor(p.End));
        return flows.Sum(f => f.InflationPresentValue) / (Notional * annuity);
    }
}
