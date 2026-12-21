using System;
using Hybridizer.Runtime.CUDAImports;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>Allocation-free Hagan volatility and damped least squares. One independent fit per thread.</summary>
    public sealed class SabrKernels
    {
        // Use symmetry to keep z positive, then rationalize the smaller numerator when z < rho.
        [Kernel]
        private static double Ratio(double z, double rho)
        {
            if (Math.Abs(z) < 1e-4)
                return 1 - rho * z / 2 + (2 - 3 * rho * rho) * z * z / 12;
            if (z < 0)
            {
                z = -z;
                rho = -rho;
            }
            double d = z - rho;
            double root = Math.Sqrt(d * d + (1 - rho) * (1 + rho));
            double argument = d < 0 ? (1 + rho) / (root - d) : (root + d) / (1 - rho);
            return z / Math.Log(argument);
        }

        [Kernel]
        internal static double Volatility(double distance, double scale, double shape, double expiry,
            double beta, double alpha, double rho, double nu)
        {
            double correction = (2 - 3 * rho * rho) * nu * nu / 24;
            double level = alpha / scale;
            if (beta >= 0)
            {
                double cev = (1 - beta) * level;
                correction += cev * cev / 24 + rho * beta * nu * level / 4;
            }
            return level * Ratio(nu * distance / alpha, rho) * (1 + expiry * correction) / shape;
        }

        // A non-positive asymptotic volatility is outside the useful range of the expansion.
        [Kernel]
        private static double Cost(int start, int end, double[] points, double expiry, double beta,
            double alpha, double rho, double nu, double[] residuals, int write)
        {
            double sum = 0;
            for (int j = start; j < end; ++j)
            {
                int k = 4 * j;
                double vol = Volatility(points[k], points[k + 1], points[k + 2], expiry, beta, alpha, rho, nu);
                if (!(vol > 0)) return double.MaxValue;
                double r = vol - points[k + 3];
                if (write != 0) residuals[j] = r;
                sum += r * r;
            }
            return sum;
        }

        // Accumulate the six independent entries of J'J and the three of -J'r in registers.
        // Scale the alpha column by alpha so the same step rule works for normal and Black quotes.
        [Kernel]
        private static void Step(int start, int end, double[] points, double expiry, double beta,
            double alpha, double rho, double nu, double damping, out double da, out double dr, out double dn)
        {
            const double h = 1e-5;
            double hr = Math.Min(h, 0.5 * (1 - Math.Abs(rho)));
            double aa = 0, ar = 0, an = 0, rr = 0, rn = 0, nn = 0;
            double a = 0, r = 0, n = 0;
            for (int j = start; j < end; ++j)
            {
                int k = 4 * j;
                double x = points[k], s = points[k + 1], w = points[k + 2];
                double error = points[k + 3] - Volatility(x, s, w, expiry, beta, alpha, rho, nu);
                double ja = (Volatility(x, s, w, expiry, beta, alpha * (1 + h), rho, nu)
                    - Volatility(x, s, w, expiry, beta, alpha * (1 - h), rho, nu)) / (2 * h);
                double jr = (Volatility(x, s, w, expiry, beta, alpha, rho + hr, nu)
                    - Volatility(x, s, w, expiry, beta, alpha, rho - hr, nu)) / (2 * hr);
                double jn = (Volatility(x, s, w, expiry, beta, alpha, rho, nu + h)
                    - Volatility(x, s, w, expiry, beta, alpha, rho, nu - h)) / (2 * h);
                aa += ja * ja;
                ar += ja * jr;
                an += ja * jn;
                rr += jr * jr;
                rn += jr * jn;
                nn += jn * jn;
                a += ja * error;
                r += jr * error;
                n += jn * error;
            }

            // Positive diagonal damping permits elimination without pivoting even for weak skew.
            double ridge = damping * Math.Max(1e-30, (aa + rr + nn) / 3);
            aa += ridge;
            rr += ridge - ar * ar / aa;
            rn -= ar * an / aa;
            nn += ridge - an * an / aa;
            r -= ar * a / aa;
            n -= an * a / aa;
            dn = (n - rn * r / rr) / (nn - rn * rn / rr);
            dr = (r - rn * dn) / rr;
            da = alpha * (a - ar * dr - an * dn) / aa;
        }

        /// <summary>Fit slice i in the flat buffers prepared by SabrBatch.</summary>
        [Kernel]
        public static void FitAt(int i, double tolerance, int maxIterations, int[] offsets, double[] inputs,
            double[] points, int[] validation, double[] output, double[] residuals, int[] status, int[] iterations)
        {
            iterations[i] = 0;
            status[i] = validation[i];
            if (validation[i] != 0) return;

            int start = offsets[i], end = offsets[i + 1];
            double expiry = inputs[5 * i], beta = inputs[5 * i + 1];
            double alpha = inputs[5 * i + 2], rho = inputs[5 * i + 3], nu = inputs[5 * i + 4];
            double cost = Cost(start, end, points, expiry, beta, alpha, rho, nu, residuals, 0);
            if (!(cost < double.MaxValue))
            {
                status[i] = (int)SabrStatus.NumericalFailure;
                return;
            }

            double damping = 1e-3;
            int steps = 0;
            while (Math.Sqrt(cost / (end - start)) > tolerance && steps < maxIterations && damping < 1e12)
            {
                ++steps;
                double da, dr, dn;
                Step(start, end, points, expiry, beta, alpha, rho, nu, damping, out da, out dr, out dn);
                double a = alpha + da, r = rho + dr, n = nu + dn;
                if (a > 0 && a < double.MaxValue && Math.Abs(r) < 1 && n >= 0 && n < double.MaxValue)
                {
                    double trial = Cost(start, end, points, expiry, beta, a, r, n, residuals, 0);
                    if (trial < cost)
                    {
                        alpha = a;
                        rho = r;
                        nu = n;
                        cost = trial;
                        damping = Math.Max(1e-12, damping * 0.2);
                        continue;
                    }
                }
                damping *= 10;
            }

            double rms = Math.Sqrt(Cost(start, end, points, expiry, beta, alpha, rho, nu, residuals, 1) / (end - start));
            output[4 * i] = alpha;
            output[4 * i + 1] = rho;
            output[4 * i + 2] = nu;
            output[4 * i + 3] = rms;
            iterations[i] = steps;
            status[i] = rms <= tolerance ? (int)SabrStatus.Converged
                : steps == maxIterations ? (int)SabrStatus.IterationLimit : (int)SabrStatus.Stalled;
        }

        /// <summary>Grid-stride entry point. Inputs and outputs are disjoint so repeated launches restart identically.</summary>
        [EntryPoint("SabrKernels_Fit_Array")]
        public static void FitArray(int count, double tolerance, int maxIterations, int[] offsets, double[] inputs,
            double[] points, int[] validation, double[] output, double[] residuals, int[] status, int[] iterations)
        {
            for (int i = threadIdx.x + blockIdx.x * blockDim.x; i < count; i += gridDim.x * blockDim.x)
                FitAt(i, tolerance, maxIterations, offsets, inputs, points, validation, output, residuals, status, iterations);
        }
    }
}
