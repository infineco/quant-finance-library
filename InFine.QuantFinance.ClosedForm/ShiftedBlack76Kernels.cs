using Hybridizer.Runtime.CUDAImports;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>
    /// Kernel-compatible shifted (displaced) Black-76: the forward <c>F + shift</c> is lognormal, so a call pays
    /// <c>max(F - K, 0) = max((F + shift) - (K + shift), 0)</c> and is priced by <see cref="Black76Kernels"/> on the shifted
    /// forward and strike. It lets Black quote a rate that is zero or slightly negative, as long as
    /// <c>F + shift &gt; 0</c> and <c>K + shift &gt; 0</c>. No allocation, no exceptions.
    /// </summary>
    /// <remarks>
    /// Conventions are those of <see cref="Black76Kernels"/> (degenerate inputs give the intrinsic value, a shifted
    /// forward or strike that is not positive is the degenerate limit). The Greeks need no kernel of their own:
    /// <c>Black76Kernels.Greeks(sign, F + shift, K + shift, ...)</c> returns them, every derivative being taken with
    /// respect to F or K (the shift is a constant). The volatility is the lognormal volatility of <c>F + shift</c>.
    /// </remarks>
    public sealed class ShiftedBlack76Kernels
    {
        /// <summary>
        /// Shifted Black-76 price: <see cref="Black76Kernels.Price"/> on <c>forward + shift</c> and <c>strike + shift</c>.
        /// </summary>
        /// <param name="sign">+1 for a call, -1 for a put.</param>
        /// <param name="forward">forward of the underlying for the option expiry.</param>
        /// <param name="strike">strike.</param>
        /// <param name="discountFactor">discount factor from the payment date to the valuation date.</param>
        /// <param name="maturity">time to expiry in years.</param>
        /// <param name="sigma">shifted lognormal volatility.</param>
        /// <param name="shift">displacement added to the forward and the strike.</param>
        [Kernel]
        public static double Price(int sign, double forward, double strike, double discountFactor,
            double maturity, double sigma, double shift)
        {
            return Black76Kernels.Price(sign, forward + shift, strike + shift, discountFactor, maturity, sigma);
        }

        /// <summary>
        /// Shifted Black-76 implied volatility: <see cref="ImpliedVolatilityKernels.Black76"/> on
        /// <c>forward + shift</c> and <c>strike + shift</c>; NaN when either is not positive (conventions of that kernel).
        /// </summary>
        [Kernel]
        public static double ImpliedVolatility(int sign, double price, double forward, double strike,
            double discountFactor, double maturity, double shift)
        {
            return ImpliedVolatilityKernels.Black76(sign, price, forward + shift, strike + shift, discountFactor, maturity);
        }

        /// <summary>
        /// Evaluates one option of a batch: writes the shifted Black-76 price of element <paramref name="index"/>.
        /// </summary>
        [Kernel]
        public static void PriceAt(int index, double[] price, int[] sign, double[] forward, double[] strike,
            double[] discountFactor, double[] maturity, double[] sigma, double[] shift)
        {
            price[index] = Price(sign[index], forward[index], strike[index], discountFactor[index],
                maturity[index], sigma[index], shift[index]);
        }

        /// <summary>
        /// Evaluates a batch of shifted Black-76 prices, one option per array element.
        /// </summary>
        [EntryPoint("ShiftedBlack76Kernels_Price_Array")]
        public static void PriceArray(int count, double[] price, int[] sign, double[] forward, double[] strike,
            double[] discountFactor, double[] maturity, double[] sigma, double[] shift)
        {
            for (int k = threadIdx.x + blockDim.x * blockIdx.x; k < count; k += blockDim.x * gridDim.x)
            {
                PriceAt(k, price, sign, forward, strike, discountFactor, maturity, sigma, shift);
            }
        }

        /// <summary>
        /// Evaluates one option of a batch: writes the shifted Black-76 implied volatility of element
        /// <paramref name="index"/>.
        /// </summary>
        [Kernel]
        public static void ImpliedVolatilityAt(int index, double[] volatility, int[] sign, double[] price,
            double[] forward, double[] strike, double[] discountFactor, double[] maturity, double[] shift)
        {
            volatility[index] = ImpliedVolatility(sign[index], price[index], forward[index], strike[index],
                discountFactor[index], maturity[index], shift[index]);
        }

        /// <summary>
        /// Evaluates a batch of shifted Black-76 implied volatilities, one option per array element.
        /// </summary>
        [EntryPoint("ShiftedBlack76Kernels_ImpliedVolatility_Array")]
        public static void ImpliedVolatilityArray(int count, double[] volatility, int[] sign, double[] price,
            double[] forward, double[] strike, double[] discountFactor, double[] maturity, double[] shift)
        {
            for (int k = threadIdx.x + blockDim.x * blockIdx.x; k < count; k += blockDim.x * gridDim.x)
            {
                ImpliedVolatilityAt(k, volatility, sign, price, forward, strike, discountFactor, maturity, shift);
            }
        }
    }
}
