using System;

namespace InFine.QuantFinance.LongstaffSchwartz
{
    /// <summary>Price estimate of a Monte Carlo valuation.</summary>
    public sealed class LongstaffSchwartzResult
    {
        internal LongstaffSchwartzResult(double price, double standardError, int pathCount, int exercisedPathCount)
        {
            Price = price;
            StandardError = standardError;
            PathCount = pathCount;
            ExercisedPathCount = exercisedPathCount;
        }

        /// <summary>Mean of the discounted cash flows of the exercise policy over the paths.</summary>
        public double Price { get; }

        /// <summary>
        /// Standard error of <see cref="Price"/> over the paths (sample standard deviation divided by the square root of the number of
        /// paths). It measures the sampling noise of the cash flows only, not the bias of the policy (see
        /// <see cref="MultiFactorLongstaffSchwartz"/>).
        /// </summary>
        public double StandardError { get; }

        /// <summary>Number of paths averaged.</summary>
        public int PathCount { get; }

        /// <summary>Number of paths exercised before maturity.</summary>
        public int ExercisedPathCount { get; }
    }

    /// <summary>
    /// Exercise rule fitted by <see cref="MultiFactorLongstaffSchwartz.Train"/>: one continuation-value regression per exercise date
    /// but the last. A null regressor means that the fit was impossible at that date (too few in-the-money paths for the basis, or a
    /// rank-deficient design); the rule then never exercises early at that date.
    /// </summary>
    public sealed class ExercisePolicy
    {
        readonly int[] _exerciseIndices;
        readonly MultiFactorRegressor[] _regressors;

        internal ExercisePolicy(int[] exerciseIndices, MultiFactorRegressor[] regressors)
        {
            _exerciseIndices = exerciseIndices;
            _regressors = regressors;
        }

        /// <summary>Grid indices of the exercise dates, increasing; the last is the maturity. Copy.</summary>
        public int[] ExerciseIndices { get { return (int[])_exerciseIndices.Clone(); } }

        /// <summary>Regression of the date <paramref name="exerciseDate"/> (position in <see cref="ExerciseIndices"/>); null at maturity and when the fit failed.</summary>
        public MultiFactorRegressor Regressor(int exerciseDate)
        {
            return _regressors[exerciseDate];
        }

        internal int Count { get { return _exerciseIndices.Length; } }

        internal int GridIndex(int exerciseDate) { return _exerciseIndices[exerciseDate]; }
    }

    /// <summary>
    /// Longstaff-Schwartz least-squares Monte Carlo for American and Bermudan options on one or several assets, on the host.
    /// <para>
    /// <b>Algorithm</b> (Longstaff and Schwartz, 2001). Over simulated paths (<see cref="MultiAssetPaths"/>) it works backwards
    /// from the maturity, where the cash flow is the exercise value. At each earlier exercise date it regresses the discounted
    /// cash flows of the current policy, expressed at that date, on a <see cref="PolynomialBasis"/> of the spots of the assets
    /// (optionally with the exercise value itself as an extra basis function), over the in-the-money paths only, and exercises
    /// where the exercise value exceeds the fitted continuation value. The least-squares problem is solved by QR
    /// (<see cref="MultiFactorRegressor"/>). The basis is made of the monomials of total degree at most p; with the default degree 2
    /// on two assets it is <c>1, S1, S2, S1^2, S1 S2, S2^2</c>.
    /// </para>
    /// <para>
    /// <b>Conventions.</b> Exercise is possible at the given grid indices (all of them from 1 by default) and at maturity, never
    /// at time 0, as in <see cref="LongstaffSchwartz{Spot, Discounting, CashFlowSource, Regressor, ParallelExecutor}"/>; the price
    /// is the mean of the discounted cash flows. Discounting is deterministic, given as discount factors on the grid.
    /// </para>
    /// <para>
    /// <b>Bias.</b> The estimate is low-biased with respect to the true value as far as the exercise policy is suboptimal (a
    /// finite basis), and high-biased by the in-sample fit; with the same paths for fitting and pricing (<see cref="Price"/>) the
    /// two effects compete and the regression noise shrinks like the number of basis functions over the number of in-the-money
    /// paths. <see cref="Train"/> followed by <see cref="Value"/> on independent paths gives a genuinely low-biased estimate (the
    /// value of an implementable policy) whose <see cref="LongstaffSchwartzResult.StandardError"/> is a valid confidence band
    /// for that policy value.
    /// </para>
    /// <para>
    /// <b>CPU only.</b> The GPU algorithm of this assembly (<see cref="LongstaffSchwartz{Spot, Discounting, CashFlowSource, Regressor, ParallelExecutor}"/>)
    /// is bound to the single-factor quadratic regressor; see <see cref="MultiFactorRegressor"/> for what a GPU multi-factor
    /// version would need. Host side only: no Hybridizer type is used, so it runs where the Hybridizer runtime does not load.
    /// The instance is immutable; a call is single-threaded.
    /// </para>
    /// </summary>
    public sealed class MultiFactorLongstaffSchwartz
    {
        readonly IMultiAssetCashFlowSource _product;
        readonly double[] _discountFactors;
        readonly int[] _exerciseIndices;
        readonly PolynomialBasis _basis;
        readonly RegressionScaling _scaling;

        /// <summary>Creates the pricer.</summary>
        /// <param name="product">Exercise value of the option.</param>
        /// <param name="discountFactors">Discount factor from time 0 to each grid time of the paths (index 0 is 1).</param>
        /// <param name="exerciseIndices">
        /// Increasing grid indices at which exercise is allowed, in <c>[1, discountFactors.Length - 1]</c>, the last being the
        /// maturity (<c>discountFactors.Length - 1</c>); null for every grid time after time 0 (American on the grid).
        /// </param>
        /// <param name="degree">Maximal total degree of the polynomial basis (default 2).</param>
        /// <param name="includePayoff">Adds the exercise value as a basis function (default false).</param>
        /// <param name="scaling">Conditioning of the regression variables (default: standardised).</param>
        public MultiFactorLongstaffSchwartz(IMultiAssetCashFlowSource product, double[] discountFactors, int[] exerciseIndices = null,
            int degree = 2, bool includePayoff = false, RegressionScaling scaling = RegressionScaling.Standardize)
        {
            if (product == null) throw new ArgumentNullException(nameof(product));
            if (discountFactors == null) throw new ArgumentNullException(nameof(discountFactors));
            if (discountFactors.Length < 2) throw new ArgumentException("At least two grid times are required.", nameof(discountFactors));
            for (int i = 0; i < discountFactors.Length; ++i)
                if (!(discountFactors[i] > 0.0) || double.IsInfinity(discountFactors[i]))
                    throw new ArgumentOutOfRangeException(nameof(discountFactors), "Discount factors must be positive and finite.");
            int last = discountFactors.Length - 1;
            if (exerciseIndices == null)
            {
                exerciseIndices = new int[last];
                for (int i = 0; i < last; ++i) exerciseIndices[i] = i + 1;
            }
            else
            {
                if (exerciseIndices.Length < 1) throw new ArgumentException("At least the maturity must be an exercise date.", nameof(exerciseIndices));
                for (int i = 0; i < exerciseIndices.Length; ++i)
                {
                    if (exerciseIndices[i] < 1 || exerciseIndices[i] > last)
                        throw new ArgumentOutOfRangeException(nameof(exerciseIndices), $"Exercise index {exerciseIndices[i]} is outside [1, {last}].");
                    if (i > 0 && exerciseIndices[i] <= exerciseIndices[i - 1])
                        throw new ArgumentException("Exercise indices must be strictly increasing.", nameof(exerciseIndices));
                }
                if (exerciseIndices[exerciseIndices.Length - 1] != last)
                    throw new ArgumentException("The last exercise index must be the maturity (the last grid time).", nameof(exerciseIndices));
                exerciseIndices = (int[])exerciseIndices.Clone();
            }
            _product = product;
            _discountFactors = (double[])discountFactors.Clone();
            _exerciseIndices = exerciseIndices;
            _basis = new PolynomialBasis(product.AssetCount, degree, includePayoff);
            _scaling = scaling;
        }

        /// <summary>Discount factors for a flat continuously compounded rate: <c>exp(-rate * times[i])</c>.</summary>
        public static double[] FlatDiscountFactors(double rate, double[] times)
        {
            if (times == null) throw new ArgumentNullException(nameof(times));
            var df = new double[times.Length];
            for (int i = 0; i < df.Length; ++i) df[i] = Math.Exp(-rate * times[i]);
            return df;
        }

        /// <summary>The regression basis.</summary>
        public PolynomialBasis Basis { get { return _basis; } }

        void Check(MultiAssetPaths paths)
        {
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            if (paths.AssetCount != _product.AssetCount)
                throw new ArgumentException($"The paths have {paths.AssetCount} assets, the product {_product.AssetCount}.", nameof(paths));
            if (paths.TimeCount != _discountFactors.Length)
                throw new ArgumentException($"The paths have {paths.TimeCount} grid times, there are {_discountFactors.Length} discount factors.", nameof(paths));
        }

        /// <summary>Fits the exercise rule on <paramref name="paths"/>.</summary>
        public ExercisePolicy Train(MultiAssetPaths paths)
        {
            Check(paths);
            var regressors = new MultiFactorRegressor[_exerciseIndices.Length];
            Backward(paths, regressors, new double[paths.PathCount]);
            return new ExercisePolicy(_exerciseIndices, regressors);
        }

        /// <summary>
        /// Fits the exercise rule on <paramref name="paths"/> and prices with the same paths (the original Longstaff-Schwartz
        /// estimator); see the class remarks on its bias.
        /// </summary>
        public LongstaffSchwartzResult Price(MultiAssetPaths paths)
        {
            Check(paths);
            var regressors = new MultiFactorRegressor[_exerciseIndices.Length];
            var pv = new double[paths.PathCount];
            int exercised = Backward(paths, regressors, pv);
            return Summarise(pv, exercised);
        }

        /// <summary>
        /// Prices with a rule fitted earlier by <see cref="Train"/>, on paths that should be independent of those it was fitted on:
        /// each path exercises at the first date where its exercise value is positive and exceeds the fitted continuation value.
        /// </summary>
        public LongstaffSchwartzResult Value(ExercisePolicy policy, MultiAssetPaths paths)
        {
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            Check(paths);
            if (policy.Count != _exerciseIndices.Length)
                throw new ArgumentException("The policy was fitted for other exercise dates.", nameof(policy));
            int d = paths.AssetCount;
            var spots = new double[d];
            var pv = new double[paths.PathCount];
            int exercised = 0;
            for (int s = 0; s < paths.PathCount; ++s)
            {
                for (int j = 0; j < policy.Count; ++j)
                {
                    int t = policy.GridIndex(j);
                    paths.GetSpots(s, t, spots);
                    double h = _product.FlowIfExercise(spots);
                    if (h <= 0.0) continue;
                    MultiFactorRegressor regressor = policy.Regressor(j);
                    if (regressor == null)
                    {
                        if (j < policy.Count - 1) continue;
                    }
                    else if (!(h > regressor.Evaluate(spots, 0, h)))
                    {
                        continue;
                    }
                    pv[s] = h * _discountFactors[t];
                    if (j < policy.Count - 1) ++exercised;
                    break;
                }
            }
            return Summarise(pv, exercised);
        }

        /// <summary>Backward induction; fills the regressors and the present value of each path's cash flow; returns the number of early exercises.</summary>
        int Backward(MultiAssetPaths paths, MultiFactorRegressor[] regressors, double[] pv)
        {
            int n = paths.PathCount;
            int d = paths.AssetCount;
            int last = _exerciseIndices.Length - 1;
            var spots = new double[d];
            var exerciseTime = new int[n];

            int tMaturity = _exerciseIndices[last];
            for (int s = 0; s < n; ++s)
            {
                paths.GetSpots(s, tMaturity, spots);
                pv[s] = _product.FlowIfExercise(spots) * _discountFactors[tMaturity];
                exerciseTime[s] = last;
            }

            var states = new double[n * d];
            var payoffs = new double[n];
            var targets = new double[n];
            var pathOf = new int[n];
            for (int j = last - 1; j >= 0; --j)
            {
                int t = _exerciseIndices[j];
                double df = _discountFactors[t];
                int count = 0;
                for (int s = 0; s < n; ++s)
                {
                    paths.GetSpots(s, t, spots);
                    double h = _product.FlowIfExercise(spots);
                    if (!(h > 0.0)) continue;
                    Array.Copy(spots, 0, states, count * d, d);
                    payoffs[count] = h;
                    targets[count] = pv[s] / df;
                    pathOf[count] = s;
                    ++count;
                }
                if (!MultiFactorRegressor.TryFit(_basis, _scaling, count, states, payoffs, targets, out MultiFactorRegressor regressor))
                    continue;
                regressors[j] = regressor;
                for (int i = 0; i < count; ++i)
                {
                    double h = payoffs[i];
                    if (h > regressor.Evaluate(states, i * d, h))
                    {
                        int s = pathOf[i];
                        pv[s] = h * df;
                        exerciseTime[s] = j;
                    }
                }
            }

            int exercised = 0;
            for (int s = 0; s < n; ++s)
                if (exerciseTime[s] < last) ++exercised;
            return exercised;
        }

        static LongstaffSchwartzResult Summarise(double[] pv, int exercised)
        {
            int n = pv.Length;
            double mean = 0.0;
            for (int s = 0; s < n; ++s) mean += pv[s];
            mean /= n;
            double ss = 0.0;
            for (int s = 0; s < n; ++s)
            {
                double c = pv[s] - mean;
                ss += c * c;
            }
            double standardError = n > 1 ? Math.Sqrt(ss / (n - 1) / n) : 0.0;
            return new LongstaffSchwartzResult(mean, standardError, n, exercised);
        }
    }
}
