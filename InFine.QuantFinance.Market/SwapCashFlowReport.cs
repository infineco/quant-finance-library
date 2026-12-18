using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market
{
    /// <summary>The leg contributing a coupon to a vanilla swap.</summary>
    public enum SwapLeg
    {
        Fixed,
        Floating,
    }

    /// <summary>One coupon as seen by the swap holder, in units of the notional currency.</summary>
    /// <param name="Leg">The leg that generated the coupon.</param>
    /// <param name="Coupon">Original dates, year fraction, rate and amount before applying the leg sign.</param>
    /// <param name="SignedAmount">Amount after applying the leg sign. Positive means cash received.</param>
    /// <param name="DiscountFactor">Payment-date discount factor back to the valuation date.</param>
    public readonly record struct SwapCashFlowRow(SwapLeg Leg, LegCashFlow Coupon, double SignedAmount, double DiscountFactor)
    {
        /// <summary>The signed contribution to the swap NPV.</summary>
        public double PresentValue => SignedAmount * DiscountFactor;
    }

    /// <summary>
    /// A snapshot of the coupons explaining a <see cref="VanillaSwap"/> NPV. Floating rates are simple forwards
    /// over the adjusted accrual periods plus spread, including periods starting today. No historical fixings,
    /// fixing lag or payment lag are applied.
    /// </summary>
    public sealed class SwapCashFlowReport
    {
        /// <summary>The reference date of the discount curve.</summary>
        public DateOnly ValuationDate { get; }

        /// <summary>Whether the holder pays or receives fixed.</summary>
        public SwapDirection Direction { get; }

        /// <summary>Fixed coupons followed by floating coupons, in schedule order within each leg.</summary>
        public IReadOnlyList<SwapCashFlowRow> Rows { get; }

        /// <summary>Sum of signed fixed coupon present values.</summary>
        public double FixedLegPv { get; }

        /// <summary>Sum of signed floating coupon present values.</summary>
        public double FloatingLegPv { get; }

        /// <summary>Sum of both signed leg values, without rounding individual contributions.</summary>
        public double Npv => FixedLegPv + FloatingLegPv;

        /// <summary>Build a report using one curve for discounting and projection.</summary>
        public static SwapCashFlowReport Create(VanillaSwap swap, IYieldCurve curve) => Create(swap, curve, curve);

        /// <summary>Project floating coupons on the forecast curve and discount both legs on the discount curve.</summary>
        public static SwapCashFlowReport Create(VanillaSwap swap, IYieldCurve discountCurve, IYieldCurve forecastCurve)
        {
            ArgumentNullException.ThrowIfNull(swap);
            ArgumentNullException.ThrowIfNull(discountCurve);
            ArgumentNullException.ThrowIfNull(forecastCurve);
            return new SwapCashFlowReport(swap, discountCurve, forecastCurve);
        }

        private SwapCashFlowReport(VanillaSwap swap, IYieldCurve discountCurve, IYieldCurve forecastCurve)
        {
            ValuationDate = discountCurve.ReferenceDate;
            Direction = swap.Direction;
            var rows = new List<SwapCashFlowRow>(swap.FixedPeriods.Count + swap.FloatingPeriods.Count);
            var fixedSign = Direction == SwapDirection.Payer ? -1.0 : 1.0;
            FixedLegPv = AddLeg(SwapLeg.Fixed, swap.FixedLegCashFlows(), fixedSign);
            FloatingLegPv = AddLeg(SwapLeg.Floating, swap.FloatingLegCashFlows(forecastCurve), -fixedSign);
            Rows = rows.AsReadOnly();

            double AddLeg(SwapLeg leg, IReadOnlyList<LegCashFlow> coupons, double sign)
            {
                var pv = 0.0;
                foreach (var coupon in coupons)
                {
                    var row = new SwapCashFlowRow(leg, coupon, sign * coupon.Amount, discountCurve.DiscountFactor(coupon.PaymentDate));
                    rows.Add(row);
                    pv += row.PresentValue;
                }
                return pv;
            }
        }
    }
}
