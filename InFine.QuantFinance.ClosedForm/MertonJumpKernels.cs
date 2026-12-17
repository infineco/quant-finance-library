using System;
using Hybridizer.Runtime.CUDAImports;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>Double-precision Merton kernels for validated inputs. Sign is +1 for calls and -1 for puts.</summary>
    public sealed class MertonJumpKernels
    {
        /// <summary>Scalar price with maximum term count and probability tail bound across both legs.</summary>
        [Kernel]
        public static double Price(int sign, double spot, double strike, double maturity, double rate,
            double dividendYield, double sigma, double intensity, double logMean, double logVolatility,
            double tolerance, int maxTerms, out int terms, out double tailBound)
        {
            double mean = intensity * maturity;
            if (mean == 0.0 || spot == 0.0 || strike == 0.0 || (logMean == 0.0 && logVolatility == 0.0))
            {
                terms = 1;
                tailBound = 0.0;
                return BlackScholesKernels.Price(sign, spot, strike, maturity, rate, dividendYield, sigma);
            }

            double jumpVariance = logVolatility * logVolatility;
            double a = logMean + 0.5 * jumpVariance;
            double variance = sigma * sigma * maturity;
            double logForwardRatio = Math.Log(spot / strike) + (rate - dividendYield) * maturity
                - mean * HullWhiteKernels.Expm1(a);

            // Multiplying the probability of n jumps by exp(n*a - mean*expm1(a)) changes
            // its Poisson mean to mean*exp(a). Never form this potentially enormous factor.
            double asset = Leg(sign, mean * Math.Exp(a), logForwardRatio, a, variance, jumpVariance,
                0.5, tolerance, maxTerms, out int assetTerms, out double assetTail);
            double cash = Leg(sign, mean, logForwardRatio, a, variance, jumpVariance,
                -0.5, tolerance, maxTerms, out int cashTerms, out double cashTail);
            terms = Math.Max(assetTerms, cashTerms);
            tailBound = Math.Max(assetTail, cashTail);
            double prepaid = spot * Math.Exp(-dividendYield * maturity);
            double discountedStrike = strike * Math.Exp(-rate * maturity);
            double value = sign * (prepaid * asset - discountedStrike * cash);
            return Math.Max(value, Math.Max(0.0, sign * (prepaid - discountedStrike)));
        }

        [Kernel]
        private static double Leg(int sign, double mean, double logForwardRatio, double a,
            double variance, double jumpVariance, double shift, double tolerance, int maxTerms,
            out int terms, out double tailBound)
        {
            // Scale the modal mass to one. The endpoints are integer-valued doubles so
            // that extending the interval past Int32.MaxValue cannot wrap around.
            double lo = (int)mean, hi = lo, n = lo;
            double left = 1.0, right = 1.0, weight = 1.0;
            double sum = 0.0, mass = 0.0;
            terms = 0;
            while (true)
            {
                double x = logForwardRatio + n * a;
                double v = Math.Sqrt(variance + n * jumpVariance);
                double probability = v > 0.0 ? NormalDistribution.Cdf(sign * (x / v + shift * v))
                    : (sign * x > 0.0 ? 1.0 : (x == 0.0 ? 0.5 : 0.0));
                sum += weight * probability;
                mass += weight;
                ++terms;

                // Bound each omitted tail by its first weight times a geometric series:
                // subsequent ratios are at most (lo-1)/mean and mean/(hi+2), respectively.
                double lower = left * lo / (mean - lo + 1.0);
                double upper = right * mean / (hi + 1.0) * (hi + 2.0) / (hi + 2.0 - mean);
                double omitted = lower + upper;
                tailBound = omitted / (mass + omitted);
                if (tailBound <= tolerance || terms >= maxTerms)
                    return sum / mass;

                if (lower > upper)
                {
                    left *= lo / mean;
                    lo -= 1.0;
                    weight = left;
                    n = lo;
                }
                else
                {
                    hi += 1.0;
                    right *= mean / hi;
                    weight = right;
                    n = hi;
                }
            }
        }

        /// <summary>
        /// Grid-stride batch for one jump law. Supply separate buffers of at least count elements.
        /// Each estimate converged if its tailBound is at most tolerance.
        /// </summary>
        [EntryPoint("MertonJumpKernels_Price_Array")]
        public static void PriceArray(int count, double[] price, int[] terms, double[] tailBound, int[] sign,
            double[] spot, double[] strike, double[] maturity, double[] rate, double[] dividendYield, double[] sigma,
            double intensity, double logMean, double logVolatility, double tolerance, int maxTerms)
        {
            for (int k = threadIdx.x + blockDim.x * blockIdx.x; k < count; k += blockDim.x * gridDim.x)
            {
                price[k] = Price(sign[k], spot[k], strike[k], maturity[k], rate[k], dividendYield[k], sigma[k],
                    intensity, logMean, logVolatility, tolerance, maxTerms, out int used, out double tail);
                terms[k] = used;
                tailBound[k] = tail;
            }
        }
    }
}
