using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market
{
    /// <summary>
    /// A tenor basis swap: two floating legs on the same dates range, one on a short index tenor that carries a spread (e.g. 3M
    /// Euribor plus the basis) against one on a longer index tenor without spread (e.g. 6M Euribor). Its quote is the spread of
    /// the short leg that sets the value to zero, so it is the instrument that bootstraps the projection curve of the short
    /// tenor once the curve of the longer tenor and the discount curve are known.
    /// <para>
    /// The curve of the reference (longer) tenor and the day count are fixed at construction. The curve being solved by
    /// <see cref="PiecewiseYieldCurveBuilder.WithDiscountCurve"/> is the one of the spread leg:
    /// <see cref="ICurveInstrument.ImpliedRate(IYieldCurve, IYieldCurve)"/> takes the discount curve and that curve. Coupons accrue on the adjusted
    /// schedule dates and pay at the adjusted end of each period without payment lag, each floating rate being the simple
    /// forward of its own accrual period (no fixing lag), as in <see cref="VanillaSwap"/>. This is QuantLib's
    /// <c>IborIborBasisSwapRateHelper</c> with the spread on the bootstrapped base index (<c>bootstrapBaseCurve = true</c>).
    /// </para>
    /// </summary>
    public sealed class TenorBasisSwap : ICurveInstrument
    {
        private readonly AccrualPeriod[] _spreadLeg;
        private readonly AccrualPeriod[] _referenceLeg;

        /// <summary>A basis swap from explicit leg schedules.</summary>
        /// <param name="spreadSchedule">Schedule of the short-tenor leg that carries the spread.</param>
        /// <param name="referenceSchedule">Schedule of the longer-tenor leg, paid without spread.</param>
        /// <param name="dayCounter">Accrual convention of both legs (and of their indexes).</param>
        /// <param name="referenceCurve">The curve that projects the rates of the reference leg.</param>
        /// <param name="spread">The spread over the short-tenor index (only <see cref="Npv"/> uses it).</param>
        /// <param name="notional">Notional of both legs.</param>
        public TenorBasisSwap(Schedule spreadSchedule, Schedule referenceSchedule, IDayCounter dayCounter, IYieldCurve referenceCurve,
            double spread = 0.0, double notional = 1.0)
        {
            ArgumentNullException.ThrowIfNull(spreadSchedule);
            ArgumentNullException.ThrowIfNull(referenceSchedule);
            ArgumentNullException.ThrowIfNull(dayCounter);
            ArgumentNullException.ThrowIfNull(referenceCurve);
            if (!double.IsFinite(spread))
                throw new ArgumentOutOfRangeException(nameof(spread), spread, "The spread must be finite.");
            _spreadLeg = ToArray(spreadSchedule.GetAccrualPeriods(dayCounter));
            _referenceLeg = ToArray(referenceSchedule.GetAccrualPeriods(dayCounter));
            DayCounter = dayCounter;
            ReferenceCurve = referenceCurve;
            Spread = spread;
            Notional = notional;
        }

        /// <summary>
        /// A spot-starting basis swap of the given tenor with the market conventions of <paramref name="conventions"/> (calendar, spot
        /// lag, business-day convention, end-of-month rule, floating day counter): both legs start at the spot date and end one
        /// tenor later (unadjusted), generated backward, the spread leg every <paramref name="spreadFrequency"/> and the reference
        /// leg every <paramref name="referenceFrequency"/>. For 3M against 6M Euribor use
        /// <see cref="SwapConventions.EurSixMonth"/>, <see cref="Frequency.Quarterly"/> and <see cref="Frequency.Semiannual"/>.
        /// </summary>
        /// <param name="tradeDate">The trade date.</param>
        /// <param name="tenor">The tenor of the swap, e.g. "5Y".</param>
        /// <param name="referenceCurve">The curve that projects the reference leg (6M Euribor in the example).</param>
        /// <param name="conventions">The market conventions.</param>
        /// <param name="spreadFrequency">Payment frequency (index tenor) of the spread leg.</param>
        /// <param name="referenceFrequency">Payment frequency (index tenor) of the reference leg.</param>
        /// <param name="spread">The spread of the spread leg.</param>
        /// <param name="notional">The notional.</param>
        public static TenorBasisSwap FromTenor(DateOnly tradeDate, Period tenor, IYieldCurve referenceCurve, SwapConventions conventions,
            Frequency spreadFrequency = Frequency.Quarterly, Frequency referenceFrequency = Frequency.Semiannual, double spread = 0.0,
            double notional = 1.0)
        {
            ArgumentNullException.ThrowIfNull(conventions);
            var start = Deposit.SpotDate(tradeDate, conventions.Calendar, conventions.SpotLag);
            var end = tenor.AddTo(start, conventions.EndOfMonth);
            Schedule Leg(Frequency frequency) => new ScheduleBuilder(start, end)
                .WithFrequency(frequency)
                .WithCalendar(conventions.Calendar)
                .WithConvention(conventions.Convention)
                .WithEndOfMonth(conventions.EndOfMonth)
                .Build();
            return new TenorBasisSwap(Leg(spreadFrequency), Leg(referenceFrequency), conventions.FloatingDayCounter, referenceCurve, spread,
                notional);
        }

        /// <summary>The accrual periods of the spread (short-tenor) leg.</summary>
        public IReadOnlyList<AccrualPeriod> SpreadLegPeriods => _spreadLeg;

        /// <summary>The accrual periods of the reference (longer-tenor) leg.</summary>
        public IReadOnlyList<AccrualPeriod> ReferenceLegPeriods => _referenceLeg;

        /// <summary>The accrual convention of both legs.</summary>
        public IDayCounter DayCounter { get; }

        /// <summary>The curve that projects the reference leg.</summary>
        public IYieldCurve ReferenceCurve { get; }

        /// <summary>The spread of the spread leg.</summary>
        public double Spread { get; }

        /// <summary>The notional of both legs.</summary>
        public double Notional { get; }

        /// <summary>The earliest accrual start of the two legs.</summary>
        public DateOnly StartDate => _spreadLeg[0].Start < _referenceLeg[0].Start ? _spreadLeg[0].Start : _referenceLeg[0].Start;

        /// <summary>The later of the two legs' last accrual ends (also their last payment dates): the bootstrap pillar.</summary>
        public DateOnly MaturityDate => _spreadLeg[^1].End > _referenceLeg[^1].End ? _spreadLeg[^1].End : _referenceLeg[^1].End;

        /// <summary>The annuity of the spread leg per unit notional, <c>sum tau_j P_d(T_j)</c>: the value of one unit of spread.</summary>
        public double SpreadLegAnnuity(IYieldCurve discountCurve) => Annuity(_spreadLeg, discountCurve);

        /// <summary>
        /// The present value per unit notional of the spread leg without its spread, <c>sum tau_j F_j P_d(T_j)</c>, <c>F_j</c> the simple
        /// forward of the period on <paramref name="spreadForecastCurve"/>.
        /// </summary>
        public double SpreadLegPresentValue(IYieldCurve discountCurve, IYieldCurve spreadForecastCurve) =>
            FloatingLeg(_spreadLeg, discountCurve, spreadForecastCurve);

        /// <summary>
        /// The present value per unit notional of the reference leg, <c>sum tau_k F_k P_d(T_k)</c>, with the forwards of
        /// <see cref="ReferenceCurve"/>.
        /// </summary>
        public double ReferenceLegPresentValue(IYieldCurve discountCurve) => FloatingLeg(_referenceLeg, discountCurve, ReferenceCurve);

        /// <summary>
        /// The spread of the short leg that sets the value to zero: <c>(reference leg - short leg without spread) / annuity</c>. This is
        /// the quote of the swap.
        /// </summary>
        public double ParSpread(IYieldCurve discountCurve, IYieldCurve spreadForecastCurve) =>
            (ReferenceLegPresentValue(discountCurve) - SpreadLegPresentValue(discountCurve, spreadForecastCurve)) /
            SpreadLegAnnuity(discountCurve);

        /// <summary>
        /// The value, at the reference date of the discount curve, of receiving the spread leg (index plus <see cref="Spread"/>) and
        /// paying the reference leg: <c>N (short leg + spread A - reference leg)</c>.
        /// </summary>
        public double Npv(IYieldCurve discountCurve, IYieldCurve spreadForecastCurve) =>
            Notional * (SpreadLegPresentValue(discountCurve, spreadForecastCurve) + Spread * SpreadLegAnnuity(discountCurve) -
                        ReferenceLegPresentValue(discountCurve));

        /// <summary>The par spread when one curve discounts and projects the spread leg (the reference curve stays <see cref="ReferenceCurve"/>).</summary>
        double ICurveInstrument.ImpliedRate(IYieldCurve curve) => ParSpread(curve, curve);

        /// <summary>
        /// The par spread with the discount curve and the (bootstrapped) forecast curve of the spread leg, the quote of the swap in
        /// <see cref="PiecewiseYieldCurveBuilder.WithDiscountCurve"/>.
        /// </summary>
        double ICurveInstrument.ImpliedRate(IYieldCurve discountCurve, IYieldCurve forecastCurve) => ParSpread(discountCurve, forecastCurve);

        private static double FloatingLeg(AccrualPeriod[] periods, IYieldCurve discountCurve, IYieldCurve forecastCurve)
        {
            ArgumentNullException.ThrowIfNull(discountCurve);
            ArgumentNullException.ThrowIfNull(forecastCurve);
            var pv = 0.0;
            foreach (var period in periods)
                pv += period.YearFraction * Deposit.SimpleForward(forecastCurve, period.Start, period.End, period.YearFraction) *
                      discountCurve.DiscountFactor(period.End);
            return pv;
        }

        private static double Annuity(AccrualPeriod[] periods, IYieldCurve discountCurve)
        {
            ArgumentNullException.ThrowIfNull(discountCurve);
            var annuity = 0.0;
            foreach (var period in periods)
                annuity += period.YearFraction * discountCurve.DiscountFactor(period.End);
            return annuity;
        }

        private static AccrualPeriod[] ToArray(IReadOnlyList<AccrualPeriod> periods)
        {
            var result = new AccrualPeriod[periods.Count];
            for (var i = 0; i < result.Length; i++) result[i] = periods[i];
            return result;
        }
    }
}
