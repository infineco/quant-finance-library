using System;

namespace InFine.QuantFinance.Market
{
    /// <summary>
    /// An instrument quoted by a rate, usable as a bootstrap input: the curve-implied value of the quote is a function
    /// of discount factors up to <see cref="MaturityDate"/> only.
    /// <para>
    /// Two pricing frameworks share the interface. In the single-curve one (<see cref="ImpliedRate(IYieldCurve)"/>) one curve
    /// discounts and projects. In the dual-curve one (<see cref="ImpliedRate(IYieldCurve, IYieldCurve)"/>, used by
    /// <see cref="PiecewiseYieldCurveBuilder.WithDiscountCurve"/>) the curve being bootstrapped only projects the floating
    /// rate and a separate, already built curve discounts.
    /// </para>
    /// </summary>
    public interface ICurveInstrument
    {
        /// <summary>The last date whose discount factor the implied rate depends on: the pillar the bootstrapper solves at.</summary>
        DateOnly MaturityDate { get; }

        /// <summary>The quote implied by <paramref name="curve"/> (deposit rate, FRA rate, par swap rate...).</summary>
        double ImpliedRate(IYieldCurve curve);

        /// <summary>
        /// The quote implied by a forecast curve <paramref name="forecastCurve"/> (the one being bootstrapped, which projects the
        /// floating rates) and a separate <paramref name="discountCurve"/> (which discounts every cash flow).
        /// <para>
        /// The default implementation returns <see cref="ImpliedRate(IYieldCurve)"/> on the forecast curve and ignores the
        /// discount curve: it is right for instruments whose quote is a forward rate of the projection curve alone, such as
        /// <see cref="Deposit"/> and <see cref="ForwardRateAgreement"/> (as in QuantLib, where their helpers never use the
        /// discounting curve of a bootstrap). An instrument whose quote involves discounting, such as <see cref="VanillaSwap"/> or
        /// <see cref="OisSwap"/>, overrides it with its par rate on the two curves. The pillar stays <see cref="MaturityDate"/>.
        /// </para>
        /// </summary>
        /// <param name="discountCurve">The curve that discounts, built beforehand.</param>
        /// <param name="forecastCurve">The curve that projects the floating rates.</param>
        double ImpliedRate(IYieldCurve discountCurve, IYieldCurve forecastCurve) => ImpliedRate(forecastCurve);
    }
}
