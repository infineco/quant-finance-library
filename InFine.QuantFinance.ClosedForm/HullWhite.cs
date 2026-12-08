using System;
using System.Collections.Generic;
using InFine.QuantFinance.Numerics;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>Payer (right to pay the fixed rate) or receiver (right to receive it) swaption.</summary>
    public enum SwaptionType
    {
        /// <summary>Right to enter the swap paying fixed: a put on the fixed-leg bond.</summary>
        Payer = 1,

        /// <summary>Right to enter the swap receiving fixed: a call on the fixed-leg bond.</summary>
        Receiver = -1,
    }

    /// <summary>
    /// One-factor Hull-White model <c>dr = (theta(t) - a r) dt + sigma dW</c> fitted to an initial discount curve: host API over
    /// <see cref="HullWhiteKernels"/> (the formulas and conventions are documented there). Times are year fractions on the
    /// curve's clock; arguments are validated (exceptions), the kernels never throw.
    /// <para>
    /// The curve is given as two functions, <c>P(0, t)</c> and the instantaneous forward <c>f(0, t)</c>, so that any curve fits:
    /// for an <c>InFine.QuantFinance.Market.IYieldCurve</c> pass <c>curve.DiscountFactor</c> and <c>curve.InstantaneousForward</c>;
    /// for a compiled curve use the <see cref="HullWhite(double, double, CompiledDiscountCurve)"/> constructor. Prices only read
    /// <c>P(0, t)</c>; <c>f(0, t)</c> enters <see cref="Phi"/>, i.e. the level of the short rate.
    /// </para>
    /// <para>
    /// <b>Two curves.</b> The short rate is the one of the curve above, the discount (OIS) curve. A floating index (Euribor) is
    /// projected on a second curve, set with <see cref="WithForecastCurve"/>: the model assumes that the ratio of the forecast to
    /// the discount forward factors of every period is deterministic (the derivation is in <see cref="HullWhiteKernels"/>). The
    /// instruments on that index are the <c>Index*</c> methods (<see cref="IndexCaplet"/>, <see cref="IndexCap"/>,
    /// <see cref="IndexSwaption"/>, <see cref="IndexForwardSwapRate"/>); they reduce to the single-curve prices when the forecast
    /// curve is the discount curve (the default). The single-curve methods (<see cref="Caplet"/>, <see cref="Swaption"/>, ...)
    /// are unchanged: they price an index that is the discount curve itself, which is what QuantLib 1.44's
    /// <c>AnalyticCapFloorEngine</c> and <c>JamshidianSwaptionEngine</c> do for every index.
    /// </para>
    /// </summary>
    public sealed class HullWhite
    {
        private readonly Func<double, double> _discountFactor;
        private readonly Func<double, double> _instantaneousForward;
        private readonly Func<double, double> _forecastDiscountFactor;

        /// <summary>Creates the model on a curve given by its discount function and instantaneous forward.</summary>
        /// <param name="meanReversion">a, positive.</param>
        /// <param name="volatility">sigma, non-negative (0 is the deterministic limit).</param>
        /// <param name="discountFactor">t -&gt; P(0, t), positive with P(0, 0) = 1.</param>
        /// <param name="instantaneousForward">t -&gt; f(0, t) = -d ln P(0, t) / dt.</param>
        public HullWhite(double meanReversion, double volatility, Func<double, double> discountFactor, Func<double, double> instantaneousForward)
            : this(meanReversion, volatility, discountFactor, instantaneousForward, null)
        {
        }

        private HullWhite(double meanReversion, double volatility, Func<double, double> discountFactor, Func<double, double> instantaneousForward,
            Func<double, double> forecastDiscountFactor)
        {
            if (!(meanReversion > 0.0) || double.IsInfinity(meanReversion))
                throw new ArgumentOutOfRangeException(nameof(meanReversion), meanReversion, "The mean reversion must be finite and positive.");
            BlackScholes.RequireNonNegative(volatility, nameof(volatility));
            _discountFactor = discountFactor ?? throw new ArgumentNullException(nameof(discountFactor));
            _instantaneousForward = instantaneousForward ?? throw new ArgumentNullException(nameof(instantaneousForward));
            _forecastDiscountFactor = forecastDiscountFactor;
            MeanReversion = meanReversion;
            Volatility = volatility;
        }

        /// <summary>Creates the model on a compiled curve (the same evaluation as on the device).</summary>
        public HullWhite(double meanReversion, double volatility, CompiledDiscountCurve curve)
            : this(meanReversion, volatility, Check(curve).DiscountFactor, curve.InstantaneousForward)
        {
        }

        /// <summary>a.</summary>
        public double MeanReversion { get; }

        /// <summary>sigma.</summary>
        public double Volatility { get; }

        /// <summary>The same curves (discount and forecast) with other parameters.</summary>
        public HullWhite WithParameters(double meanReversion, double volatility)
            => new HullWhite(meanReversion, volatility, _discountFactor, _instantaneousForward, _forecastDiscountFactor);

        /// <summary>
        /// The same model and discount curve with the forecast curve <paramref name="forecastDiscountFactor"/> (<c>t -&gt; F(0, t)</c>,
        /// positive with F(0, 0) = 1) for the <c>Index*</c> methods; the short rate stays the one of the discount curve.
        /// </summary>
        public HullWhite WithForecastCurve(Func<double, double> forecastDiscountFactor)
            => new HullWhite(MeanReversion, Volatility, _discountFactor, _instantaneousForward,
                forecastDiscountFactor ?? throw new ArgumentNullException(nameof(forecastDiscountFactor)));

        /// <summary>True when a forecast curve was set with <see cref="WithForecastCurve"/>; otherwise the forecast curve is the discount curve.</summary>
        public bool HasForecastCurve => _forecastDiscountFactor != null;

        /// <summary><c>F(0, t)</c> of the forecast curve (the discount curve when none was set).</summary>
        public double ForecastDiscountFactor(double t)
        {
            RequireTime(t, nameof(t));
            if (_forecastDiscountFactor == null) return DiscountFactor(t);
            var p = _forecastDiscountFactor(t);
            if (!(p > 0.0) || double.IsInfinity(p))
                throw new InvalidOperationException($"The forecast curve returned the discount factor {p} at t = {t}.");
            return p;
        }

        /// <summary>
        /// The deterministic basis of the period <c>[start, end]</c>:
        /// <c>rho = (F(0, start) / F(0, end)) (D(0, end) / D(0, start))</c>, the ratio of the forecast to the discount forward factor
        /// (1 when the forecast curve is the discount curve).
        /// </summary>
        public double BasisRatio(double start, double end)
        {
            RequireOrderedTimes(start, end);
            return ForecastDiscountFactor(start) / ForecastDiscountFactor(end) * (DiscountFactor(end) / DiscountFactor(start));
        }

        /// <summary>The forecast simple forward rate of the period <c>[start, end]</c> with accrual <paramref name="accrual"/> on the initial curves.</summary>
        public double ForecastRate(double start, double end, double accrual)
        {
            RequireOrderedTimes(start, end);
            if (!(accrual > 0.0) || double.IsInfinity(accrual))
                throw new ArgumentOutOfRangeException(nameof(accrual), accrual, "The accrual must be finite and positive.");
            return (ForecastDiscountFactor(start) / ForecastDiscountFactor(end) - 1.0) / accrual;
        }

        /// <summary>P(0, t) of the initial curve.</summary>
        public double DiscountFactor(double t)
        {
            RequireTime(t, nameof(t));
            var p = _discountFactor(t);
            if (!(p > 0.0) || double.IsInfinity(p))
                throw new InvalidOperationException($"The curve returned the discount factor {p} at t = {t}.");
            return p;
        }

        /// <summary><c>phi(t) = f(0, t) + sigma^2 B(0, t)^2 / 2</c>, so that <c>r(t) = x(t) + phi(t)</c> and <c>E[x(t)] = 0</c>.</summary>
        public double Phi(double t)
        {
            RequireTime(t, nameof(t));
            return HullWhiteKernels.Phi(MeanReversion, Volatility, _instantaneousForward(t), t);
        }

        /// <summary><c>theta(t) = f'(0, t) + a f(0, t) + sigma^2 (1 - exp(-2 a t)) / (2 a)</c>, by a central difference of f.
        /// Informative only: neither the prices nor the simulation use it.</summary>
        public double Theta(double t)
        {
            RequireTime(t, nameof(t));
            double h = 1e-5 * Math.Max(1.0, t);
            double lo = Math.Max(0.0, t - h), hi = t + h;
            double slope = (_instantaneousForward(hi) - _instantaneousForward(lo)) / (hi - lo);
            return slope + MeanReversion * _instantaneousForward(t) + HullWhiteKernels.StateVariance(MeanReversion, Volatility, t);
        }

        /// <summary>Variance of the state <c>x(t)</c> (and of the short rate) seen from 0.</summary>
        public double StateVariance(double t)
        {
            RequireTime(t, nameof(t));
            return HullWhiteKernels.StateVariance(MeanReversion, Volatility, t);
        }

        /// <summary>The zero-coupon bond <c>P(t, T)</c> given the state <c>x(t)</c>; equal to the curve at <c>t = 0, x = 0</c>.</summary>
        public double ZeroCouponBond(double t, double maturity, double state)
        {
            RequireOrderedTimes(t, maturity);
            RequireFinite(state, nameof(state));
            return Math.Exp(HullWhiteKernels.LogZeroBond(MeanReversion, Volatility, Math.Log(DiscountFactor(t)), Math.Log(DiscountFactor(maturity)),
                t, maturity, state));
        }

        /// <summary>The zero-coupon bond <c>P(t, T)</c> given the short rate <c>r(t)</c>, i.e. with <c>x = r - phi(t)</c>.</summary>
        public double ZeroCouponBondFromShortRate(double t, double maturity, double shortRate)
        {
            RequireFinite(shortRate, nameof(shortRate));
            return ZeroCouponBond(t, maturity, shortRate - Phi(t));
        }

        /// <summary>
        /// European option expiring at <paramref name="expiry"/> on the zero-coupon bond maturing at <paramref name="maturity"/>.
        /// </summary>
        public double ZeroCouponBondOption(OptionType type, double expiry, double maturity, double strike)
        {
            RequireType(type);
            RequireOrderedTimes(expiry, maturity);
            BlackScholes.RequireNonNegative(strike, nameof(strike));
            return HullWhiteKernels.ZeroBondOption((int)type, MeanReversion, Volatility, DiscountFactor(expiry), DiscountFactor(maturity),
                expiry, maturity, strike);
        }

        /// <summary>
        /// Caplet on the simple rate over <c>[start, end]</c>, fixed at <paramref name="start"/> and paid at
        /// <paramref name="end"/>: <c>notional accrual (L - K)^+</c>.
        /// </summary>
        public double Caplet(double start, double end, double accrual, double strike, double notional = 1.0)
            => CapletFloorlet(1, start, end, accrual, strike, notional);

        /// <summary>Floorlet: <c>notional accrual (K - L)^+</c> paid at <paramref name="end"/>.</summary>
        public double Floorlet(double start, double end, double accrual, double strike, double notional = 1.0)
            => CapletFloorlet(-1, start, end, accrual, strike, notional);

        /// <summary>Cap: the sum of the caplets of the periods <c>[starts[i], ends[i]]</c> with their accruals.</summary>
        public double Cap(IReadOnlyList<double> starts, IReadOnlyList<double> ends, IReadOnlyList<double> accruals, double strike, double notional = 1.0)
            => CapFloor(1, starts, ends, accruals, strike, notional);

        /// <summary>Floor: the sum of the floorlets.</summary>
        public double Floor(IReadOnlyList<double> starts, IReadOnlyList<double> ends, IReadOnlyList<double> accruals, double strike, double notional = 1.0)
            => CapFloor(-1, starts, ends, accruals, strike, notional);

        /// <summary>
        /// European option expiring at <paramref name="expiry"/> on the cash flows <paramref name="cashFlows"/> paid at
        /// <paramref name="paymentTimes"/> (all after the expiry, all positive), by Jamshidian's decomposition.
        /// </summary>
        public double CouponBondOption(OptionType type, double expiry, IReadOnlyList<double> paymentTimes, IReadOnlyList<double> cashFlows, double strike)
        {
            RequireType(type);
            if (!(strike > 0.0) || double.IsInfinity(strike))
                throw new ArgumentOutOfRangeException(nameof(strike), strike, "The strike must be finite and positive.");
            var (times, discounts) = PaymentDiscounts(expiry, paymentTimes);
            var flows = PositiveArray(cashFlows, times.Length, nameof(cashFlows));
            return Checked(HullWhiteKernels.CouponBondOption((int)type, MeanReversion, Volatility, expiry, DiscountFactor(expiry), times.Length,
                times, discounts, flows, 1.0, 0.0, strike));
        }

        /// <summary>
        /// European swaption of notional <paramref name="notional"/> on the swap starting at <paramref name="expiry"/> whose fixed
        /// leg pays <c>fixedRate * accruals[i]</c> at <c>paymentTimes[i]</c>; the floating leg is worth <c>1 - P(T_0, T_n)</c>
        /// per unit notional at expiry (it is reset at the expiry and paid until the last fixed payment).
        /// </summary>
        public double Swaption(SwaptionType type, double expiry, IReadOnlyList<double> paymentTimes, IReadOnlyList<double> accruals,
            double fixedRate, double notional = 1.0)
        {
            if (type != SwaptionType.Payer && type != SwaptionType.Receiver)
                throw new ArgumentOutOfRangeException(nameof(type), type, "Swaption type must be Payer or Receiver.");
            BlackScholes.RequireNonNegative(fixedRate, nameof(fixedRate));
            BlackScholes.RequireNonNegative(notional, nameof(notional));
            var (times, discounts) = PaymentDiscounts(expiry, paymentTimes);
            var tau = PositiveArray(accruals, times.Length, nameof(accruals));
            return notional * Checked(HullWhiteKernels.Swaption((int)type, MeanReversion, Volatility, expiry, DiscountFactor(expiry), times.Length,
                times, discounts, tau, fixedRate));
        }

        /// <summary>
        /// Jamshidian's critical short rate <c>r* = x* + phi(T_0)</c> of a swaption: the short rate at expiry at which the
        /// underlying swap is worth zero.
        /// </summary>
        public double SwaptionCriticalShortRate(double expiry, IReadOnlyList<double> paymentTimes, IReadOnlyList<double> accruals, double fixedRate)
        {
            BlackScholes.RequireNonNegative(fixedRate, nameof(fixedRate));
            var (times, discounts) = PaymentDiscounts(expiry, paymentTimes);
            var tau = PositiveArray(accruals, times.Length, nameof(accruals));
            var x = Checked(HullWhiteKernels.CriticalState(MeanReversion, Volatility, expiry, Math.Log(DiscountFactor(expiry)), times.Length,
                times, discounts, tau, fixedRate, 1.0, 1.0));
            return x + Phi(expiry);
        }

        /// <summary>The forward swap rate <c>(P(0, T_0) - P(0, T_n)) / sum_i accruals[i] P(0, T_i)</c> on the initial curve.</summary>
        public double ForwardSwapRate(double start, IReadOnlyList<double> paymentTimes, IReadOnlyList<double> accruals)
        {
            var (times, discounts) = PaymentDiscounts(start, paymentTimes);
            var tau = PositiveArray(accruals, times.Length, nameof(accruals));
            double annuity = 0.0;
            for (int i = 0; i < times.Length; i++) annuity += tau[i] * discounts[i];
            return (DiscountFactor(start) - discounts[^1]) / annuity;
        }

        /// <summary>
        /// Caplet on the index projected on the forecast curve: <c>notional accrual (L - K)^+</c> with <c>L</c> fixed at
        /// <paramref name="start"/> and paid at <paramref name="end"/>, discounted on the model's curve. <c>(1 + accrual K)</c> puts on
        /// the discount bond of strike <c>rho / (1 + accrual K)</c> (<see cref="HullWhiteKernels.CapletWithBasis"/>). Equal to
        /// <see cref="Caplet"/> without a forecast curve.
        /// </summary>
        public double IndexCaplet(double start, double end, double accrual, double strike, double notional = 1.0)
            => IndexCapletFloorlet(1, start, end, accrual, strike, notional);

        /// <summary>Floorlet on the forecast-curve index: <c>notional accrual (K - L)^+</c> paid at <paramref name="end"/>.</summary>
        public double IndexFloorlet(double start, double end, double accrual, double strike, double notional = 1.0)
            => IndexCapletFloorlet(-1, start, end, accrual, strike, notional);

        /// <summary>Cap on the forecast-curve index: the sum of the caplets of the periods <c>[starts[i], ends[i]]</c>.</summary>
        public double IndexCap(IReadOnlyList<double> starts, IReadOnlyList<double> ends, IReadOnlyList<double> accruals, double strike, double notional = 1.0)
            => IndexCapFloor(1, starts, ends, accruals, strike, notional);

        /// <summary>Floor on the forecast-curve index: the sum of the floorlets.</summary>
        public double IndexFloor(IReadOnlyList<double> starts, IReadOnlyList<double> ends, IReadOnlyList<double> accruals, double strike, double notional = 1.0)
            => IndexCapFloor(-1, starts, ends, accruals, strike, notional);

        /// <summary>
        /// European swaption of notional <paramref name="notional"/> expiring at <paramref name="expiry"/> on a swap whose fixed leg pays
        /// <c>fixedRate * fixedAccruals[k]</c> at <c>fixedPaymentTimes[k]</c> and whose floating leg pays the index of the forecast curve
        /// over the periods <c>[floatingStarts[i], floatingEnds[i]]</c> (all times at or after the expiry; the periods may start after
        /// it, a spot lag). The floating coupon <c>i</c> is worth <c>rho_i D(t, S_i) - D(t, E_i)</c>, so the swaption is the option
        /// on a signed combination of OIS bonds, priced by <see cref="HullWhiteKernels.BondPortfolioOption"/>. Equal to
        /// <see cref="Swaption"/> without a forecast curve when the floating leg is contiguous and starts at the expiry.
        /// </summary>
        public double IndexSwaption(SwaptionType type, double expiry, IReadOnlyList<double> fixedPaymentTimes, IReadOnlyList<double> fixedAccruals,
            double fixedRate, IReadOnlyList<double> floatingStarts, IReadOnlyList<double> floatingEnds, double notional = 1.0)
        {
            if (type != SwaptionType.Payer && type != SwaptionType.Receiver)
                throw new ArgumentOutOfRangeException(nameof(type), type, "Swaption type must be Payer or Receiver.");
            BlackScholes.RequireNonNegative(fixedRate, nameof(fixedRate));
            BlackScholes.RequireNonNegative(notional, nameof(notional));
            var (times, discounts, weights) = SwapBonds(expiry, fixedPaymentTimes, fixedAccruals, fixedRate, floatingStarts, floatingEnds);
            double value = HullWhiteKernels.BondPortfolioOption((int)type, MeanReversion, Volatility, expiry, DiscountFactor(expiry), times.Length,
                times, discounts, weights);
            if (double.IsNaN(value))
                throw new InvalidOperationException("Jamshidian's critical rate could not be bracketed.");
            return notional * value;
        }

        /// <summary>
        /// The forward swap rate of that swap on the initial curves: the floating leg <c>sum_i (F(0, S_i) / F(0, E_i) - 1) D(0, E_i)</c>
        /// over the annuity <c>sum_k fixedAccruals[k] D(0, T_k)</c> of the discount curve.
        /// </summary>
        public double IndexForwardSwapRate(IReadOnlyList<double> fixedPaymentTimes, IReadOnlyList<double> fixedAccruals,
            IReadOnlyList<double> floatingStarts, IReadOnlyList<double> floatingEnds)
        {
            ArgumentNullException.ThrowIfNull(fixedPaymentTimes);
            ArgumentNullException.ThrowIfNull(fixedAccruals);
            if (fixedPaymentTimes.Count == 0 || fixedAccruals.Count != fixedPaymentTimes.Count)
                throw new ArgumentException($"{fixedPaymentTimes.Count} payment times and {fixedAccruals.Count} accruals.", nameof(fixedAccruals));
            ArgumentNullException.ThrowIfNull(floatingStarts);
            ArgumentNullException.ThrowIfNull(floatingEnds);
            if (floatingStarts.Count == 0 || floatingStarts.Count != floatingEnds.Count)
                throw new ArgumentException($"{floatingStarts.Count} starts and {floatingEnds.Count} ends.", nameof(floatingEnds));
            double annuity = 0.0;
            for (int k = 0; k < fixedPaymentTimes.Count; k++)
            {
                if (!(fixedAccruals[k] > 0.0) || double.IsInfinity(fixedAccruals[k]))
                    throw new ArgumentException($"Accruals must be finite and positive (index {k}: {fixedAccruals[k]}).", nameof(fixedAccruals));
                annuity += fixedAccruals[k] * DiscountFactor(fixedPaymentTimes[k]);
            }
            double floating = 0.0;
            for (int i = 0; i < floatingStarts.Count; i++)
            {
                RequireOrderedTimes(floatingStarts[i], floatingEnds[i]);
                floating += (ForecastDiscountFactor(floatingStarts[i]) / ForecastDiscountFactor(floatingEnds[i]) - 1.0) * DiscountFactor(floatingEnds[i]);
            }
            return floating / annuity;
        }

        private (double[] Times, double[] Discounts, double[] Weights) SwapBonds(double expiry, IReadOnlyList<double> fixedPaymentTimes,
            IReadOnlyList<double> fixedAccruals, double fixedRate, IReadOnlyList<double> floatingStarts, IReadOnlyList<double> floatingEnds)
        {
            RequireTime(expiry, nameof(expiry));
            ArgumentNullException.ThrowIfNull(fixedPaymentTimes);
            ArgumentNullException.ThrowIfNull(fixedAccruals);
            ArgumentNullException.ThrowIfNull(floatingStarts);
            ArgumentNullException.ThrowIfNull(floatingEnds);
            if (fixedPaymentTimes.Count == 0 || fixedAccruals.Count != fixedPaymentTimes.Count)
                throw new ArgumentException($"{fixedPaymentTimes.Count} payment times and {fixedAccruals.Count} accruals.", nameof(fixedAccruals));
            if (floatingStarts.Count == 0 || floatingStarts.Count != floatingEnds.Count)
                throw new ArgumentException($"{floatingStarts.Count} starts and {floatingEnds.Count} ends.", nameof(floatingEnds));
            int count = fixedPaymentTimes.Count + 2 * floatingStarts.Count;
            var rawTimes = new double[count];
            var rawWeights = new double[count];
            int n = 0;
            for (int k = 0; k < fixedPaymentTimes.Count; k++)
            {
                if (!(fixedAccruals[k] > 0.0) || double.IsInfinity(fixedAccruals[k]))
                    throw new ArgumentException($"Accruals must be finite and positive (index {k}: {fixedAccruals[k]}).", nameof(fixedAccruals));
                RequireNotBefore(fixedPaymentTimes[k], expiry, nameof(fixedPaymentTimes));
                rawTimes[n] = fixedPaymentTimes[k];
                rawWeights[n++] = -fixedRate * fixedAccruals[k];
            }
            for (int i = 0; i < floatingStarts.Count; i++)
            {
                RequireNotBefore(floatingStarts[i], expiry, nameof(floatingStarts));
                RequireNotBefore(floatingEnds[i], expiry, nameof(floatingEnds));
                if (!(floatingEnds[i] > floatingStarts[i]))
                    throw new ArgumentException($"Floating periods must have a positive length (period {i}).", nameof(floatingEnds));
                rawTimes[n] = floatingStarts[i];
                rawWeights[n++] = BasisRatio(floatingStarts[i], floatingEnds[i]);
                rawTimes[n] = floatingEnds[i];
                rawWeights[n++] = -1.0;
            }

            // Sorted by time, equal times merged (a floating end on a fixed payment date, contiguous floating periods).
            Array.Sort(rawTimes, rawWeights);
            var times = new double[count];
            var weights = new double[count];
            int m = 0;
            for (int i = 0; i < count; i++)
            {
                if (m > 0 && rawTimes[i] == times[m - 1])
                {
                    weights[m - 1] += rawWeights[i];
                    continue;
                }
                times[m] = rawTimes[i];
                weights[m++] = rawWeights[i];
            }
            Array.Resize(ref times, m);
            Array.Resize(ref weights, m);
            var discounts = new double[m];
            for (int i = 0; i < m; i++) discounts[i] = DiscountFactor(times[i]);
            if (!(weights[0] > 0.0) || !(weights[m - 1] < 0.0))
                throw new ArgumentException("The swap must start with a positive floating weight and end with a negative one.", nameof(floatingStarts));
            return (times, discounts, weights);
        }

        private double IndexCapletFloorlet(int sign, double start, double end, double accrual, double strike, double notional)
        {
            RequireOrderedTimes(start, end);
            if (!(end > start))
                throw new ArgumentOutOfRangeException(nameof(end), end, "The period must have a positive length.");
            if (!(accrual > 0.0) || double.IsInfinity(accrual))
                throw new ArgumentOutOfRangeException(nameof(accrual), accrual, "The accrual must be finite and positive.");
            RequireFinite(strike, nameof(strike));
            if (!(1.0 + accrual * strike > 0.0))
                throw new ArgumentOutOfRangeException(nameof(strike), strike, "1 + accrual * strike must be positive.");
            BlackScholes.RequireNonNegative(notional, nameof(notional));
            return notional * HullWhiteKernels.CapletWithBasis(sign, MeanReversion, Volatility, DiscountFactor(start), DiscountFactor(end),
                start, end, accrual, strike, BasisRatio(start, end));
        }

        private double IndexCapFloor(int sign, IReadOnlyList<double> starts, IReadOnlyList<double> ends, IReadOnlyList<double> accruals,
            double strike, double notional)
        {
            ArgumentNullException.ThrowIfNull(starts);
            ArgumentNullException.ThrowIfNull(ends);
            ArgumentNullException.ThrowIfNull(accruals);
            if (starts.Count != ends.Count || starts.Count != accruals.Count)
                throw new ArgumentException($"{starts.Count} starts, {ends.Count} ends and {accruals.Count} accruals.", nameof(accruals));
            double sum = 0.0;
            for (int i = 0; i < starts.Count; i++)
                sum += IndexCapletFloorlet(sign, starts[i], ends[i], accruals[i], strike, notional);
            return sum;
        }

        private static void RequireNotBefore(double time, double expiry, string name)
        {
            if (!double.IsFinite(time) || !(time >= expiry))
                throw new ArgumentException($"Times must be finite and not before the expiry {expiry} (got {time}).", name);
        }

        private double CapletFloorlet(int sign, double start, double end, double accrual, double strike, double notional)
        {
            RequireOrderedTimes(start, end);
            if (!(end > start))
                throw new ArgumentOutOfRangeException(nameof(end), end, "The period must have a positive length.");
            if (!(accrual > 0.0) || double.IsInfinity(accrual))
                throw new ArgumentOutOfRangeException(nameof(accrual), accrual, "The accrual must be finite and positive.");
            RequireFinite(strike, nameof(strike));
            if (!(1.0 + accrual * strike > 0.0))
                throw new ArgumentOutOfRangeException(nameof(strike), strike, "1 + accrual * strike must be positive.");
            BlackScholes.RequireNonNegative(notional, nameof(notional));
            return notional * HullWhiteKernels.Caplet(sign, MeanReversion, Volatility, DiscountFactor(start), DiscountFactor(end),
                start, end, accrual, strike);
        }

        private double CapFloor(int sign, IReadOnlyList<double> starts, IReadOnlyList<double> ends, IReadOnlyList<double> accruals,
            double strike, double notional)
        {
            ArgumentNullException.ThrowIfNull(starts);
            ArgumentNullException.ThrowIfNull(ends);
            ArgumentNullException.ThrowIfNull(accruals);
            if (starts.Count != ends.Count || starts.Count != accruals.Count)
                throw new ArgumentException($"{starts.Count} starts, {ends.Count} ends and {accruals.Count} accruals.", nameof(accruals));
            double sum = 0.0;
            for (int i = 0; i < starts.Count; i++)
                sum += CapletFloorlet(sign, starts[i], ends[i], accruals[i], strike, notional);
            return sum;
        }

        private (double[] Times, double[] Discounts) PaymentDiscounts(double expiry, IReadOnlyList<double> paymentTimes)
        {
            RequireTime(expiry, nameof(expiry));
            ArgumentNullException.ThrowIfNull(paymentTimes);
            if (paymentTimes.Count == 0)
                throw new ArgumentException("At least one payment is required.", nameof(paymentTimes));
            var times = new double[paymentTimes.Count];
            var discounts = new double[times.Length];
            for (int i = 0; i < times.Length; i++)
            {
                times[i] = paymentTimes[i];
                if (!double.IsFinite(times[i]) || !(times[i] >= (i == 0 ? expiry : times[i - 1])))
                    throw new ArgumentException($"Payment times must be finite, non-decreasing and not before the expiry (payment {i}: {times[i]}).",
                        nameof(paymentTimes));
                discounts[i] = DiscountFactor(times[i]);
            }
            return (times, discounts);
        }

        private static double[] PositiveArray(IReadOnlyList<double> values, int count, string name)
        {
            ArgumentNullException.ThrowIfNull(values, name);
            if (values.Count != count)
                throw new ArgumentException($"{values.Count} values for {count} payments.", name);
            var result = new double[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = values[i];
                if (!(result[i] > 0.0) || double.IsInfinity(result[i]))
                    throw new ArgumentException($"Values must be finite and positive (index {i}: {result[i]}).", name);
            }
            return result;
        }

        private static double Checked(double value)
        {
            if (double.IsNaN(value))
                throw new InvalidOperationException("Jamshidian's critical rate could not be bracketed.");
            return value;
        }

        private static CompiledDiscountCurve Check(CompiledDiscountCurve curve)
            => curve ?? throw new ArgumentNullException(nameof(curve));

        private static void RequireType(OptionType type)
        {
            if (type != OptionType.Call && type != OptionType.Put)
                throw new ArgumentOutOfRangeException(nameof(type), type, "Option type must be Call or Put.");
        }

        private static void RequireTime(double t, string name)
        {
            if (!(t >= 0.0) || double.IsInfinity(t))
                throw new ArgumentOutOfRangeException(name, t, "Times must be finite and non-negative.");
        }

        private static void RequireOrderedTimes(double t, double maturity)
        {
            RequireTime(t, nameof(t));
            RequireTime(maturity, nameof(maturity));
            if (maturity < t)
                throw new ArgumentOutOfRangeException(nameof(maturity), maturity, $"The maturity must not be before {t}.");
        }

        private static void RequireFinite(double value, string name)
        {
            if (!double.IsFinite(value))
                throw new ArgumentOutOfRangeException(name, value, name + " must be finite.");
        }
    }
}
