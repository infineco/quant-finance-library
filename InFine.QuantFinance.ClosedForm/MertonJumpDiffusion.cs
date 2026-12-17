using System;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>Independent compound Poisson jumps. Each jump multiplies spot by exp(Y).</summary>
    /// <param name="Intensity">Expected number of jumps per year.</param>
    /// <param name="LogMean">Mean of the normal variate Y per jump.</param>
    /// <param name="LogVolatility">Standard deviation of Y per jump.</param>
    public readonly record struct MertonJumpParameters(double Intensity, double LogMean, double LogVolatility)
    {
        /// <summary>Annual drift subtracted from the carry, intensity times E[exp(Y) - 1].</summary>
        public double Compensator => Intensity * HullWhiteKernels.Expm1(LogMean + 0.5 * LogVolatility * LogVolatility);

        /// <summary>Rejects non-finite parameters, negative intensity or scale and unrepresentable drift.</summary>
        public void Validate()
        {
            BlackScholes.RequireNonNegative(Intensity, nameof(Intensity));
            BlackScholes.RequireFinite(LogMean, nameof(LogMean));
            BlackScholes.RequireNonNegative(LogVolatility, nameof(LogVolatility));
            BlackScholes.RequireFinite(Compensator, nameof(Compensator));
        }
    }

    /// <summary>Discounted price estimate and Poisson truncation diagnostics, including on budget exhaustion.</summary>
    /// <param name="Terms">Larger of the two leg term counts.</param>
    /// <param name="TailBound">Upper bound on omitted probability for either leg, excluding roundoff.</param>
    /// <param name="Converged">Both legs met the requested tail tolerance.</param>
    public readonly record struct MertonPrice(double Price, int Terms, double TailBound, bool Converged);

    /// <summary>European options under compensated Merton jump diffusion with continuous dividends.</summary>
    public static class MertonJumpDiffusion
    {
        /// <summary>Default absolute Poisson probability tolerance per leg.</summary>
        public const double DefaultTolerance = 1e-13;
        /// <summary>Default maximum number of counts per leg.</summary>
        public const int DefaultMaxTerms = 16384;

        /// <summary>
        /// Price with the same market conventions as <see cref="BlackScholes.Price"/>. Volatility is the
        /// annual diffusion volatility. Check <see cref="MertonPrice.Converged"/> before using the estimate.
        /// </summary>
        public static MertonPrice Price(OptionType type, double spot, double strike, double maturity,
            double rate, double dividendYield, double volatility, MertonJumpParameters jumps,
            double tolerance = DefaultTolerance, int maxTerms = DefaultMaxTerms)
        {
            ValidateModel(jumps, tolerance, maxTerms);
            return Evaluate(type, spot, strike, maturity, rate, dividendYield, volatility, jumps, tolerance, maxTerms);
        }

        private static void ValidateModel(MertonJumpParameters jumps, double tolerance, int maxTerms)
        {
            jumps.Validate();
            if (!(tolerance > 0 && tolerance < 1))
                throw new ArgumentOutOfRangeException(nameof(tolerance));
            if (maxTerms < 1)
                throw new ArgumentOutOfRangeException(nameof(maxTerms));
        }

        private static MertonPrice Evaluate(OptionType type, double spot, double strike, double maturity,
            double rate, double dividendYield, double volatility, MertonJumpParameters jumps, double tolerance, int maxTerms)
        {
            BlackScholes.Validate(type, spot, nameof(spot), strike, maturity, rate, dividendYield, volatility);
            double mean = jumps.Intensity * maturity;
            double tilted = mean * Math.Exp(jumps.LogMean + 0.5 * jumps.LogVolatility * jumps.LogVolatility);
            if (!(mean <= int.MaxValue && tilted <= int.MaxValue))
                throw new ArgumentOutOfRangeException(nameof(maturity), "Both Poisson modes must fit in Int32.");

            double price = MertonJumpKernels.Price((int)type, spot, strike, maturity, rate, dividendYield, volatility,
                jumps.Intensity, jumps.LogMean, jumps.LogVolatility, tolerance, maxTerms, out int terms, out double tail);
            return new MertonPrice(price, terms, tail, tail <= tolerance);
        }

        /// <summary>CPU batch with one jump law and one truncation policy. All arrays must have equal length.</summary>
        public static MertonPrice[] Price(OptionType[] type, double[] spot, double[] strike, double[] maturity,
            double[] rate, double[] dividendYield, double[] volatility, MertonJumpParameters jumps,
            double tolerance = DefaultTolerance, int maxTerms = DefaultMaxTerms)
        {
            ArgumentNullException.ThrowIfNull(type);
            ValidateModel(jumps, tolerance, maxTerms);
            int n = type.Length;
            if (spot?.Length != n || strike?.Length != n || maturity?.Length != n ||
                rate?.Length != n || dividendYield?.Length != n || volatility?.Length != n)
                throw new ArgumentException("All input arrays must have the same length.");
            var results = new MertonPrice[n];
            for (int i = 0; i < n; ++i)
                results[i] = Evaluate(type[i], spot[i], strike[i], maturity[i], rate[i], dividendYield[i],
                    volatility[i], jumps, tolerance, maxTerms);
            return results;
        }
    }
}
