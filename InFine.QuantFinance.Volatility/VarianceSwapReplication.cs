using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Volatility
{
    /// <summary>One European option in the static log-contract strip, per unit of variance notional.</summary>
    /// <param name="Type">Put below the forward, call at or above it.</param>
    /// <param name="Strike">Option strike K.</param>
    /// <param name="Width">Trapezoid width in strike units, half the sum of adjacent intervals.</param>
    /// <param name="Quantity">Option units 2 Width / (T K²).</param>
    /// <param name="Price">Discounted price per option from the surface.</param>
    /// <param name="Contribution">Annualised variance from this option, Quantity times Price divided by the discount factor.</param>
    public readonly record struct VarianceSwapOption(OptionType Type, double Strike, double Width,
        double Quantity, double Price, double Contribution);

    /// <summary>
    /// Fair annualised variance of a continuously monitored, uncapped swap starting today, estimated from
    /// a finite strip of European options. Assumes positive continuous paths and deterministic rates and carry.
    /// </summary>
    /// <remarks>
    /// The strip prices the log contract. Pathwise replication also needs dynamic trading in the underlying.
    /// A discrete sum of squared log returns or a capped payoff has a different fair strike.
    /// </remarks>
    public sealed class VarianceSwapReplication
    {
        private VarianceSwapReplication(double maturity, double forward, double discountFactor,
            VarianceSwapOption[] options, double fairVariance, double maxLogGap)
        {
            Maturity = maturity;
            Forward = forward;
            DiscountFactor = discountFactor;
            Options = Array.AsReadOnly(options);
            FairVariance = fairVariance;
            MaxLogGap = maxLogGap;
        }

        /// <summary>Time from valuation to expiry in years on the surface clock.</summary>
        public double Maturity { get; }

        /// <summary>Forward from the surface, including its carry and dividends.</summary>
        public double Forward { get; }

        /// <summary>Discount factor to expiry, common to the options and the swap payment.</summary>
        public double DiscountFactor { get; }

        /// <summary>Options in increasing strike order, including the forward exactly once.</summary>
        public IReadOnlyList<VarianceSwapOption> Options { get; }

        /// <summary>Sum of the option contributions in decimal variance units (0.04 for 20% flat volatility in the limit).</summary>
        public double FairVariance { get; }

        /// <summary>Lower integration cutoff. No put tail is added below this strike.</summary>
        public double LowerStrike => Options[0].Strike;

        /// <summary>Upper integration cutoff. No call tail is added above this strike.</summary>
        public double UpperStrike => Options[^1].Strike;

        /// <summary>Largest gap in log strike after inserting the forward. A spacing diagnostic, not an error bound.</summary>
        public double MaxLogGap { get; }

        /// <summary>
        /// Integrates discounted out-of-the-money prices divided by K² in strike space using the trapezoid rule,
        /// then multiplies by 2 / (T DF). At the forward, put-call parity makes either option equivalent.
        /// </summary>
        /// <param name="surface">Implied volatility surface used for both forwards and prices.</param>
        /// <param name="maturity">Positive expiry in years on the surface clock.</param>
        /// <param name="discountFactor">Positive discount factor to expiry.</param>
        /// <param name="strikes">Finite, positive, strictly increasing strikes on both sides of the forward.
        /// A missing forward is inserted and priced from the surface. Extend both wings and refine the grid
        /// separately to check convergence.</param>
        /// <exception cref="ArgumentException">Invalid inputs or a grid without a strike strictly on each side.</exception>
        /// <exception cref="InvalidOperationException">Invalid forward or unrepresentable strip.</exception>
        public static VarianceSwapReplication Replicate(VolatilitySurface surface, double maturity,
            double discountFactor, IReadOnlyList<double> strikes)
        {
            ArgumentNullException.ThrowIfNull(surface);
            ArgumentNullException.ThrowIfNull(strikes);
            if (!double.IsFinite(maturity) || maturity <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(maturity), "Expiry must be finite and positive.");
            if (!double.IsFinite(discountFactor) || discountFactor <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(discountFactor), "Discount factor must be finite and positive.");

            double forward = surface.Forwards.Forward(maturity);
            if (!double.IsFinite(forward) || forward <= 0.0)
                throw new InvalidOperationException("The surface forward must be finite and positive.");

            var grid = new List<double>(strikes.Count + 1);
            for (int i = 0; i < strikes.Count; i++)
            {
                double k = strikes[i];
                if (!double.IsFinite(k) || k <= 0.0 || (i > 0 && k <= grid[^1]))
                    throw new ArgumentException($"Strike at index {i} must be finite, positive and strictly increasing.", nameof(strikes));
                if (i > 0 && grid[^1] < forward && k > forward)
                    grid.Add(forward);
                grid.Add(k);
            }
            if (grid.Count < 3 || grid[0] >= forward || grid[^1] <= forward)
                throw new ArgumentException($"At least one strike strictly below and one strictly above {forward:R} are required.", nameof(strikes));

            var options = new VarianceSwapOption[grid.Count];
            double variance = 0.0, maxLogGap = 0.0;
            for (int i = 0; i < grid.Count; i++)
            {
                double k = grid[i];
                double left = i == 0 ? k : grid[i - 1];
                double right = i == grid.Count - 1 ? k : grid[i + 1];
                double width = (right - left) / 2.0;
                double quantity = (2.0 * width / k) / k / maturity;
                OptionType type = k < forward ? OptionType.Put : OptionType.Call;
                double price = surface.Price(type, maturity, k, discountFactor);
                double contribution = quantity * (price / discountFactor);
                variance += contribution;
                if (!(quantity > 0.0) || !double.IsFinite(variance))
                    throw new InvalidOperationException($"Cannot represent the variance strip at strike {k:R}.");
                options[i] = new VarianceSwapOption(type, k, width, quantity, price, contribution);
                maxLogGap = Math.Max(maxLogGap, Math.Log(k) - Math.Log(left));
            }
            return new VarianceSwapReplication(maturity, forward, discountFactor, options, variance, maxLogGap);
        }
    }
}
