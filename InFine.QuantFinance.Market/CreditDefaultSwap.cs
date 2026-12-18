using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market;

/// <summary>Unadjusted accrual boundaries and independently rolled premium payment date.</summary>
public sealed record CdsPeriod(DateOnly Start, DateOnly End, DateOnly PaymentDate);

/// <summary>Signed reference-date PVs for the chosen protection side; clean NPV includes the accrued rebate.</summary>
public sealed record CdsValue(double PremiumLeg, double ProtectionLeg, double AccruedPremium,
    double Upfront, double AccrualOnDefault, double RiskyAnnuity, double ParSpread)
{
    public double DirtyNpv => PremiumLeg + ProtectionLeg + Upfront;
    public double Npv => DirtyNpv + AccruedPremium;
}

/// <summary>
/// Quarterly CDS on unadjusted March/June/September/December 20ths. Default settlement is immediate.
/// See docs/single-name-cds.md for clean price, step-in and day-count definitions.
/// </summary>
public sealed class CreditDefaultSwap
{
    public DateOnly StepInDate { get; }
    public DateOnly SettlementDate { get; }
    public DateOnly Maturity { get; }
    public double Coupon { get; }
    public double Notional { get; }
    public double Recovery { get; }
    public bool ProtectionBuyer { get; }
    public bool AccrualOnDefault { get; }
    public IDayCounter PremiumDayCounter { get; }
    public IReadOnlyList<CdsPeriod> Periods { get; }

    public CreditDefaultSwap(DateOnly stepInDate, DateOnly settlementDate, DateOnly maturity,
        double coupon, double notional = 1, double recovery = 0.4, bool protectionBuyer = true,
        bool accrualOnDefault = true, IHolidayCalendar? calendar = null,
        BusinessDayConvention paymentRoll = BusinessDayConvention.Following, IDayCounter? premiumDayCounter = null)
    {
        if (maturity <= stepInDate || maturity.Day != 20 || maturity.Month % 3 != 0)
            throw new ArgumentException("Maturity must be a quarterly 20th after step-in.", nameof(maturity));
        if (settlementDate < stepInDate || settlementDate >= maturity)
            throw new ArgumentException("Settlement must be on/after step-in and before maturity.", nameof(settlementDate));
        if (!double.IsFinite(coupon) || coupon < 0) throw new ArgumentOutOfRangeException(nameof(coupon));
        if (!double.IsFinite(notional) || notional <= 0) throw new ArgumentOutOfRangeException(nameof(notional));
        if (!double.IsFinite(recovery) || recovery < 0 || recovery >= 1) throw new ArgumentOutOfRangeException(nameof(recovery));
        StepInDate = stepInDate;
        SettlementDate = settlementDate;
        Maturity = maturity;
        Coupon = coupon;
        Notional = notional;
        Recovery = recovery;
        ProtectionBuyer = protectionBuyer;
        AccrualOnDefault = accrualOnDefault;
        PremiumDayCounter = premiumDayCounter ?? DayCounter.Actual360;
        if (PremiumDayCounter != DayCounter.Actual360 && PremiumDayCounter != DayCounter.Actual365Fixed)
            throw new ArgumentException("Premium day count must be Actual/360 or Actual/365 Fixed.", nameof(premiumDayCounter));
        calendar ??= WeekendsOnlyCalendar.Instance;
        var boundaries = new List<DateOnly> { maturity };
        while (boundaries[^1] > stepInDate) boundaries.Add(boundaries[^1].AddMonths(-3));
        boundaries.Reverse();
        var periods = new List<CdsPeriod>();
        for (int i = 1; i < boundaries.Count; i++)
        {
            var payment = calendar.Adjust(boundaries[i], paymentRoll);
            if (payment < boundaries[i]) throw new ArgumentException("Payment cannot precede accrual end.", nameof(paymentRoll));
            periods.Add(new(boundaries[i - 1], boundaries[i], payment));
        }
        Periods = periods.AsReadOnly();
    }

    /// <summary>Positive upfront fraction is paid by the buyer at cash settlement. Par spread is clean.</summary>
    public CdsValue Value(SurvivalCurve survival, IYieldCurve discount, double upfrontFraction = 0)
    {
        ArgumentNullException.ThrowIfNull(survival);
        ArgumentNullException.ThrowIfNull(discount);
        if (survival.ReferenceDate != discount.ReferenceDate || StepInDate < survival.ReferenceDate)
            throw new ArgumentException("Curves must share a reference date on/before step-in.");
        if (!double.IsFinite(upfrontFraction)) throw new ArgumentOutOfRangeException(nameof(upfrontFraction));
        double scheduled = 0, defaults = 0, accruedDefault = 0;
        foreach (var p in Periods)
        {
            scheduled += PremiumDayCounter.YearFraction(p.Start, p.End) * discount.DiscountFactor(p.PaymentDate) * survival.SurvivalProbability(p.End);
            var start = p.Start < StepInDate ? StepInDate : p.Start;
            for (var day = start; day < p.End; day = day.AddDays(1))
            {
                // Integrate within each calendar day: hazard is constant, discount is log-linear.
                // Three-point Gauss integration also handles vanishing rates without cancellation.
                double d0 = discount.DiscountFactor(day), d1 = discount.DiscountFactor(day.AddDays(1));
                if (!(d0 > 0) || !(d1 > 0) || !double.IsFinite(d0) || !double.IsFinite(d1))
                    throw new ArgumentException("Discount factors must be positive and finite.", nameof(discount));
                double h = survival.Hazard(day), q = survival.SurvivalProbability(day);
                double logRatio = Math.Log(d1 / d0) - h / 365;
                double accrual = PremiumDayCounter.YearFraction(p.Start, day);
                double dailyAccrual = PremiumDayCounter.YearFraction(day, day.AddDays(1));
                Add(0.5 - Math.Sqrt(15) / 10, 5.0 / 18);
                Add(0.5, 4.0 / 9);
                Add(0.5 + Math.Sqrt(15) / 10, 5.0 / 18);
                void Add(double x, double weight)
                {
                    double pv = weight * d0 * q * h / 365 * Math.Exp(logRatio * x);
                    defaults += pv;
                    accruedDefault += pv * (accrual + x * dailyAccrual);
                }
            }
        }
        if (!AccrualOnDefault) accruedDefault = 0;
        double rebate = PremiumDayCounter.YearFraction(Periods[0].Start, StepInDate) * discount.DiscountFactor(SettlementDate);
        double annuity = scheduled + accruedDefault - rebate;
        if (!(annuity > 0)) throw new InvalidOperationException("Clean risky annuity is non-positive.");
        double protection = (1 - Recovery) * defaults;
        double sign = ProtectionBuyer ? 1 : -1;
        return new(-sign * Notional * Coupon * (scheduled + accruedDefault), sign * Notional * protection,
            sign * Notional * Coupon * rebate, -sign * Notional * upfrontFraction * discount.DiscountFactor(SettlementDate),
            -sign * Notional * Coupon * accruedDefault, annuity, protection / annuity);
    }
}
