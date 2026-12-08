using System;
using Hybridizer.Runtime.CUDAImports;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// Kernel layer of the batched Black-Scholes finite-difference pricer: one option is one unit of work, so the option
    /// loop is what gets parallelised (one CUDA thread per option, or one host iteration) and the time loop and the
    /// tridiagonal solves run inside it. The scheme is that of <see cref="FdBlackScholesVanillaEngine"/>: Crank-Nicolson
    /// in <c>x = ln S</c> on a non-uniform grid, started by fully implicit half-steps (Rannacher), with the American
    /// projection <c>V = max(V, payoff)</c> after every step and both ends closed by the linearity of the value in S.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Kernel rules.</b> Everything here is allocation-free, exception-free, has no virtual call and takes plain
    /// <c>int</c> / <c>double</c> scalars and flat arrays. <see cref="PriceOption"/> touches no Hybridizer type, so it also
    /// runs as plain C# on any host (<see cref="FdBlackScholesBatch.RunOnHost"/> calls it directly); only
    /// <see cref="Price"/>, the grid-stride <c>[EntryPoint]</c>, reads the CUDA thread indices. The per-step arithmetic is
    /// that of <see cref="FdmKernels"/> (<see cref="FdmKernels.AssembleOperatorStrided"/>,
    /// <see cref="FdmKernels.ThetaStepStrided"/>, <see cref="FdmKernels.InterpolateCubicStrided"/>) and of
    /// <see cref="InFine.QuantFinance.Numerics.TridiagonalKernels"/>, which the host engine calls with offset 0 and stride 1.
    /// </para>
    /// <para>
    /// <b>One thread, one system.</b> The grid of option <c>j</c> and all its work arrays hold node <c>i</c> at
    /// <c>offset + i * stride</c>, <c>offset = j</c> and <c>stride = optionCount</c> on a device: the nodes of one system
    /// are far apart, but thread <c>j</c> and thread <c>j + 1</c> read neighbouring words at every node, so every global
    /// memory access of a warp is coalesced. A per-option contiguous layout would make a warp touch 32 different cache
    /// lines for each access. The Thomas algorithm is sequential in the node index, so the parallelism is across options,
    /// not inside one system (a batched cyclic reduction, <c>gtsv</c>, only pays for few, large systems).
    /// </para>
    /// <para>
    /// <b>The grid is built on the host.</b> The concentrated grid of the engine (<see cref="PdeGrid.Create"/>) solves a
    /// monotone equation by bisection per node, uses lists and <c>Math.Asinh</c>, none of which belongs in a kernel, and
    /// the grid costs about as much as a few time steps on the host. <see cref="FdBlackScholesBatch"/> therefore computes,
    /// per option, the same grid as the engine and passes it as four arrays (<c>x</c>, <c>s</c>, <c>dplus</c>,
    /// <c>dminus</c>): the kernel and the engine then solve the same discrete problem, which is what the tests compare.
    /// </para>
    /// <para>
    /// <b>Constant coefficients.</b> A batch option has a constant rate, dividend yield and volatility, so the operator
    /// <c>L</c> does not depend on time: it is assembled once per option (explicit arrays) and copied into the implicit
    /// arrays before each step, which <see cref="FdmKernels.ThetaStepStrided"/> overwrites with <c>I - theta dt L</c>. The
    /// host engine reassembles it at every step with the rate <c>(r (t1 - t0)) / (t1 - t0)</c>, which can differ from
    /// <c>r</c> in the last bit, so the two agree to a few units of the last bits of the price, not bit for bit.
    /// </para>
    /// <para>
    /// <b>Memory.</b> The kernel uses <c>4 + 10</c> arrays of <c>nodeCount * optionCount</c> doubles: the grid (read only)
    /// and the work arrays, about <c>112 * nodeCount</c> bytes per option (22 KB at 200 nodes). The sizes are known up
    /// front, the kernel allocates nothing. Split a larger book into several batches.
    /// </para>
    /// <para>
    /// The class is not static so that a HybRunner can wrap an instance of it to reach the static entry point
    /// (<c>runner.Wrap(new FdBlackScholesBatchKernels()).Price(...)</c>, as for the other wrapped kernels of the library);
    /// it has no state.
    /// </para>
    /// </remarks>
    public sealed class FdBlackScholesBatchKernels
    {
        /// <summary>
        /// Prices option <paramref name="option"/> of a batch and writes its price, delta and gamma at the spot to
        /// <c>price[option]</c>, <c>delta[option]</c> and <c>gamma[option]</c>. The grid and the work arrays of the option
        /// hold node <c>i</c> at <c>offset + i * stride</c>.
        /// </summary>
        /// <param name="option">Index of the option in the per-option arrays.</param>
        /// <param name="sign">+1 for a call, -1 for a put (<c>OptionType</c> values).</param>
        /// <param name="spot">Spot, positive.</param>
        /// <param name="strike">Strike, positive.</param>
        /// <param name="maturity">Time to expiry in years, positive.</param>
        /// <param name="volatility">Volatility, non-negative.</param>
        /// <param name="rate">Continuously compounded short rate.</param>
        /// <param name="dividendYield">Continuous dividend yield.</param>
        /// <param name="american">Non-zero for American exercise, 0 for European.</param>
        /// <param name="timeSteps">Number of time steps, at least 1 (<see cref="PdeOptions.TimeSteps"/>).</param>
        /// <param name="dampingSteps">Number of steps below maturity replaced by two fully implicit half-steps
        /// (<see cref="PdeOptions.DampingSteps"/>; 0 for none and for the implicit Euler scheme).</param>
        /// <param name="theta">Weight of the implicit operator of the other steps: 0.5 (Crank-Nicolson) or 1 (implicit Euler).</param>
        /// <param name="nodeCount">Number of nodes of every grid, at least 8.</param>
        /// <param name="x">Log-spot of the nodes, strictly increasing, at <c>offset + i * stride</c>.</param>
        /// <param name="s">Spot of the nodes, <c>exp(x)</c>, same layout.</param>
        /// <param name="dplus">Spacing to the next node, same layout (the last entry is not read).</param>
        /// <param name="dminus">Spacing to the previous node, same layout (the first entry is not read).</param>
        /// <param name="lowerExplicit">Work: sub-diagonal of <c>L</c>, same layout.</param>
        /// <param name="diagonalExplicit">Work: diagonal of <c>L</c>, same layout.</param>
        /// <param name="upperExplicit">Work: super-diagonal of <c>L</c>, same layout.</param>
        /// <param name="lowerImplicit">Work: sub-diagonal of the implicit matrix, same layout.</param>
        /// <param name="diagonalImplicit">Work: diagonal of the implicit matrix, same layout.</param>
        /// <param name="upperImplicit">Work: super-diagonal of the implicit matrix, same layout.</param>
        /// <param name="values">Work: the solution, same layout.</param>
        /// <param name="rhs">Work: right-hand side, same layout.</param>
        /// <param name="scratch">Work: modified super-diagonal of the Thomas algorithm, same layout.</param>
        /// <param name="exercise">Work: payoff at the nodes (read only for an American option), same layout.</param>
        /// <param name="offset">Index of node 0 in the grid and work arrays.</param>
        /// <param name="stride">Distance between consecutive nodes in the grid and work arrays, at least 1.</param>
        /// <param name="price">Receives the value at the spot (NaN if the system was singular).</param>
        /// <param name="delta">Receives <c>dV/dS</c> at the spot (NaN if the system was singular).</param>
        /// <param name="gamma">Receives <c>d2V/dS2</c> at the spot (NaN if the system was singular).</param>
        /// <returns>0 on success, otherwise the 1-based row of the zero pivot of a time step.</returns>
        [Kernel]
        public static int PriceOption(int option,
            int[] sign, double[] spot, double[] strike, double[] maturity, double[] volatility, double[] rate,
            double[] dividendYield, int[] american,
            int timeSteps, int dampingSteps, double theta, int nodeCount,
            double[] x, double[] s, double[] dplus, double[] dminus,
            double[] lowerExplicit, double[] diagonalExplicit, double[] upperExplicit,
            double[] lowerImplicit, double[] diagonalImplicit, double[] upperImplicit,
            double[] values, double[] rhs, double[] scratch, double[] exercise,
            int offset, int stride,
            double[] price, double[] delta, double[] gamma)
        {
            int n = nodeCount;
            double sgn = sign[option];
            double strikeValue = strike[option];
            double expiry = maturity[option];
            double spotValue = spot[option];
            bool isAmerican = american[option] != 0;

            // Payoff at maturity (also the exercise value of an American option).
            int k = offset;
            for (int i = 0; i < n; i++)
            {
                double payoff = Math.Max(sgn * (s[k] - strikeValue), 0.0);
                values[k] = payoff;
                exercise[k] = payoff;
                k += stride;
            }

            // The operator does not depend on time: assemble it once, in the explicit arrays.
            FdmKernels.AssembleOperatorStrided(s, dplus, dminus, volatility, option, 0, rate[option], dividendYield[option], n,
                false, false, lowerExplicit, diagonalExplicit, upperExplicit, offset, stride);

            int damped = dampingSteps < timeSteps ? dampingSteps : timeSteps;
            int status = 0;
            for (int i = timeSteps - 1; i >= 0 && status == 0; i--)
            {
                // The levels of TimeGrid.Create for an interval [0, T] without events, written with the same expressions.
                double below = expiry * i / timeSteps;
                double above = i == timeSteps - 1 ? expiry : expiry * (i + 1) / timeSteps;
                bool damp = timeSteps - 1 - i < damped;
                double upperTime = above;
                int parts = damp ? 2 : 1;
                for (int part = 0; part < parts && status == 0; part++)
                {
                    double lowerTime = below;
                    double stepTheta = theta;
                    if (damp)
                    {
                        lowerTime = part == 0 ? 0.5 * (below + above) : below;
                        stepTheta = 1.0;
                    }

                    int m = offset;
                    for (int node = 0; node < n; node++)
                    {
                        lowerImplicit[m] = lowerExplicit[m];
                        diagonalImplicit[m] = diagonalExplicit[m];
                        upperImplicit[m] = upperExplicit[m];
                        m += stride;
                    }
                    status = FdmKernels.ThetaStepStrided(upperTime - lowerTime, stepTheta,
                        lowerExplicit, diagonalExplicit, upperExplicit, lowerImplicit, diagonalImplicit, upperImplicit,
                        values, rhs, scratch, n, false, 0.0, false, 0.0, offset, stride);
                    if (status == 0 && isAmerican)
                    {
                        m = offset;
                        for (int node = 0; node < n; node++)
                        {
                            if (exercise[m] > values[m]) values[m] = exercise[m];
                            m += stride;
                        }
                    }
                    upperTime = lowerTime;
                }
            }

            if (status != 0)
            {
                price[option] = double.NaN;
                delta[option] = double.NaN;
                gamma[option] = double.NaN;
                return status;
            }

            double value, slope, curvature;
            FdmKernels.InterpolateCubicStrided(x, values, n, offset, stride, Math.Log(spotValue), out value, out slope, out curvature);
            price[option] = value;
            delta[option] = slope / spotValue;
            gamma[option] = (curvature - slope) / (spotValue * spotValue);
            return 0;
        }

        /// <summary>
        /// Device entry point: prices the <paramref name="optionCount"/> options of a batch in a grid-stride loop, option
        /// <c>j</c> by thread <c>j mod (gridDim.x * blockDim.x)</c> (on the host, where <c>threadIdx = 0</c> and
        /// <c>blockDim = gridDim = 1</c>, the loop covers the whole batch). The grid and work arrays hold
        /// <c>nodeCount * optionCount</c> elements, option <c>j</c> at <c>offset = j</c>, <c>stride = optionCount</c>.
        /// Arguments are those of <see cref="PriceOption"/>; <see cref="FdBlackScholesBatch.RunOnDevice"/> builds them.
        /// </summary>
        /// <param name="optionCount">Number of options.</param>
        /// <param name="sign">+1 for a call, -1 for a put.</param>
        /// <param name="spot">Spot, positive.</param>
        /// <param name="strike">Strike, positive.</param>
        /// <param name="maturity">Time to expiry in years, positive.</param>
        /// <param name="volatility">Volatility, non-negative.</param>
        /// <param name="rate">Short rate.</param>
        /// <param name="dividendYield">Dividend yield.</param>
        /// <param name="american">Non-zero for American exercise.</param>
        /// <param name="timeSteps">Number of time steps.</param>
        /// <param name="dampingSteps">Rannacher damping steps (0 for none).</param>
        /// <param name="theta">Weight of the implicit operator, 0.5 or 1.</param>
        /// <param name="nodeCount">Number of nodes of every grid.</param>
        /// <param name="x">Log-spot of the nodes.</param>
        /// <param name="s">Spot of the nodes.</param>
        /// <param name="dplus">Spacing to the next node.</param>
        /// <param name="dminus">Spacing to the previous node.</param>
        /// <param name="lowerExplicit">Work array.</param>
        /// <param name="diagonalExplicit">Work array.</param>
        /// <param name="upperExplicit">Work array.</param>
        /// <param name="lowerImplicit">Work array.</param>
        /// <param name="diagonalImplicit">Work array.</param>
        /// <param name="upperImplicit">Work array.</param>
        /// <param name="values">Work array.</param>
        /// <param name="rhs">Work array.</param>
        /// <param name="scratch">Work array.</param>
        /// <param name="exercise">Work array.</param>
        /// <param name="price">Receives the prices.</param>
        /// <param name="delta">Receives the deltas.</param>
        /// <param name="gamma">Receives the gammas.</param>
        /// <param name="status">Receives 0 per option on success, else the zero-pivot row of <see cref="PriceOption"/>.</param>
        [EntryPoint("FdBlackScholesBatchKernels_Price")]
        public static void Price(int optionCount,
            int[] sign, double[] spot, double[] strike, double[] maturity, double[] volatility, double[] rate,
            double[] dividendYield, int[] american,
            int timeSteps, int dampingSteps, double theta, int nodeCount,
            double[] x, double[] s, double[] dplus, double[] dminus,
            double[] lowerExplicit, double[] diagonalExplicit, double[] upperExplicit,
            double[] lowerImplicit, double[] diagonalImplicit, double[] upperImplicit,
            double[] values, double[] rhs, double[] scratch, double[] exercise,
            double[] price, double[] delta, double[] gamma, int[] status)
        {
            for (int j = threadIdx.x + blockDim.x * blockIdx.x; j < optionCount; j += blockDim.x * gridDim.x)
            {
                status[j] = PriceOption(j, sign, spot, strike, maturity, volatility, rate, dividendYield, american,
                    timeSteps, dampingSteps, theta, nodeCount, x, s, dplus, dminus,
                    lowerExplicit, diagonalExplicit, upperExplicit, lowerImplicit, diagonalImplicit, upperImplicit,
                    values, rhs, scratch, exercise, j, optionCount, price, delta, gamma);
            }
        }
    }
}
