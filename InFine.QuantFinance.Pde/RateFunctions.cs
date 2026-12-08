using System;
using InFine.QuantFinance.Market;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// A deterministic continuously compounded rate as a function of time, used for the short rate <c>r(t)</c> and the
    /// dividend yield <c>q(t)</c>. The engines use the integral over each time step, so discounting is exact on the grid
    /// whatever the shape of the curve. Times are years from valuation, on the same clock as the volatility and the events.
    /// </summary>
    public interface IRateFunction
    {
        /// <summary>The instantaneous rate at time <paramref name="t"/> (the instantaneous forward of a curve).</summary>
        double Rate(double t);

        /// <summary>The integral of the rate from <paramref name="t0"/> to <paramref name="t1"/>, <c>-ln(P(t1) / P(t0))</c> for a discount curve <c>P</c>; <paramref name="t0"/> not after <paramref name="t1"/>.</summary>
        double Integral(double t0, double t1);
    }

    /// <summary>A constant rate.</summary>
    public sealed class FlatRate : IRateFunction
    {
        private readonly double _rate;

        /// <summary>Creates the rate (may be negative).</summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="rate"/> is not finite.</exception>
        public FlatRate(double rate)
        {
            if (!double.IsFinite(rate))
                throw new ArgumentOutOfRangeException(nameof(rate), rate, "The rate must be finite.");
            _rate = rate;
        }

        /// <inheritdoc />
        public double Rate(double t) => _rate;

        /// <inheritdoc />
        public double Integral(double t0, double t1) => _rate * (t1 - t0);
    }

    /// <summary>
    /// The rate implied by a yield curve of the market model: the instantaneous forward for <see cref="IRateFunction.Rate"/> and
    /// <c>-ln(P(t1) / P(t0))</c> for the integral, with times measured on the curve (<see cref="IYieldCurve.DayCounter"/>
    /// from its reference date). For a dividend yield, pass a curve whose "discount factors" are
    /// <c>exp(-integral of q)</c> (a <see cref="FlatForward"/> of the yield, say).
    /// </summary>
    public sealed class CurveRate : IRateFunction
    {
        private readonly IYieldCurve _curve;

        /// <summary>Wraps the curve.</summary>
        public CurveRate(IYieldCurve curve)
        {
            _curve = curve ?? throw new ArgumentNullException(nameof(curve));
        }

        /// <inheritdoc />
        public double Rate(double t) => _curve.InstantaneousForward(t);

        /// <inheritdoc />
        public double Integral(double t0, double t1) =>
            t1 > t0 ? -Math.Log(_curve.DiscountFactor(t1) / _curve.DiscountFactor(t0)) : 0.0;
    }
}
