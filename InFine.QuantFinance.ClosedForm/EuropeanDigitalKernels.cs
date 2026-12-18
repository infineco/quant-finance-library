using Hybridizer.Runtime.CUDAImports;
using System;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>
    /// Scalar kernels for <see cref="EuropeanDigital"/>. Supply validated inputs and use sign +1
    /// for a call or -1 for a put. <see cref="Black76Kernels.Terms"/> evaluates the signed normal
    /// tails directly and returns half weights at a deterministic tie.
    /// </summary>
    public static class EuropeanDigitalKernels
    {
        /// <summary>Cash-or-nothing price: payout times exp(-r T) Phi(sign d2).</summary>
        [Kernel]
        public static double CashOrNothing(int sign, double spot, double strike, double maturity,
            double rate, double dividendYield, double sigma, double payout)
        {
            double forward = spot * Math.Exp((rate - dividendYield) * maturity);
            Black76Kernels.Terms(sign, forward, strike, sigma * Black76Kernels.SqrtMaturity(maturity),
                out _, out _, out _, out double n2);
            return payout * Math.Exp(-rate * maturity) * n2;
        }

        /// <summary>Asset-or-nothing price: spot times exp(-q T) Phi(sign d1).</summary>
        [Kernel]
        public static double AssetOrNothing(int sign, double spot, double strike, double maturity,
            double rate, double dividendYield, double sigma)
        {
            double forward = spot * Math.Exp((rate - dividendYield) * maturity);
            Black76Kernels.Terms(sign, forward, strike, sigma * Black76Kernels.SqrtMaturity(maturity),
                out _, out _, out double n1, out _);
            return spot * Math.Exp(-dividendYield * maturity) * n1;
        }
    }
}
