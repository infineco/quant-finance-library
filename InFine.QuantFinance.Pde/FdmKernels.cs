using System;
using InFine.QuantFinance.Numerics;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// The per-time-step core of the one-dimensional Black-Scholes finite-difference engines, written under the kernel
    /// rules (no allocation, no exceptions, no LINQ, no delegates) on caller-owned arrays of plain doubles, so that the
    /// host engines run it today and a batched GPU version can run it later. The engines in this library are the
    /// reference for how the pieces combine; Heston and other models reuse the grid, interpolation and projection helpers.
    /// <para>
    /// <b>The equation.</b> With <c>x = ln S</c> and calendar time <c>t</c>, the value <c>V(t, x)</c> of a claim solves
    /// <c>V_t + L V = 0</c> with <c>L V = a V_xx + mu V_x - r V</c>, <c>a = sigma(t, S)^2 / 2</c> and
    /// <c>mu = r - q - a</c> (<c>r</c> the short rate, <c>q</c> the dividend yield, both deterministic). Going backward from
    /// the payoff at maturity, one step from <c>t_hi</c> to <c>t_lo = t_hi - dt</c> of the theta scheme is
    /// <c>(I - theta dt L(t_lo)) V(t_lo) = (I + (1 - theta) dt L(t_hi)) V(t_hi)</c>: Crank-Nicolson for
    /// <c>theta = 1/2</c> (second order in time, but it does not damp the oscillations a kinked or discontinuous payoff
    /// excites, hence the fully implicit start of the engines), implicit Euler for <c>theta = 1</c>.
    /// </para>
    /// <para>
    /// <b>Space.</b> Nodes <c>x_i</c> are strictly increasing and arbitrarily spaced; <c>dplus[i] = x_{i+1} - x_i</c> and
    /// <c>dminus[i] = x_i - x_{i-1}</c> are the spacings of <see cref="InFine.QuantFinance.Numerics.Fdm1dMesher"/> (the
    /// entries beyond the ends are not read). Interior rows use the second-order three-point non-uniform stencils
    /// <c>V_x = -hp/(hm (hm+hp)) V_{i-1} + (hp-hm)/(hm hp) V_i + hm/(hp (hm+hp)) V_{i+1}</c> and
    /// <c>V_xx = 2/(hm+hp) (V_{i-1}/hm - (1/hm + 1/hp) V_i + V_{i+1}/hp)</c>, <c>hm = dminus[i]</c>, <c>hp = dplus[i]</c>.
    /// </para>
    /// <para>
    /// <b>Boundaries.</b> A <i>free</i> end assumes the value is linear in <c>S</c> there (zero gamma, exact for a call or
    /// put far from the strike and a good closure otherwise): <c>V_x = S V_S</c> is the slope of the segment to the
    /// neighbour node, <c>V_x(0) = S_0 (V_1 - V_0) / (S_1 - S_0)</c>, and the row is <c>(r - q) V_x - r V</c> (the diffusion
    /// term drops out because <c>a (V_xx - V_x) = 0</c> for a linear function of S). A <i>Dirichlet</i> end (a barrier)
    /// imposes a value at each time level: the operator row is zero and <see cref="ThetaStep"/> overwrites the equation by
    /// <c>V = g</c>. Arrays hold <c>n</c> entries; <c>lower[0]</c> and <c>upper[n-1]</c> are zero.
    /// </para>
    /// <para>
    /// <b>Stability.</b> The implicit matrix <c>I - theta dt L</c> is an M-matrix (so Thomas is stable and the solution
    /// is free of oscillation for implicit Euler) when the mesh Peclet number is at most 2, <c>|mu| h &lt;= 2 a</c> with
    /// <c>h</c> the local spacing, which holds unless the volatility is tiny against the grid spacing; central differences
    /// are used throughout, with no upwinding.
    /// </para>
    /// </summary>
    public static class FdmKernels
    {
        /// <summary>
        /// Fills the tridiagonal matrix of <c>L</c> for one time level: <c>(L V)_i = lower[i] V_{i-1} + diagonal[i] V_i +
        /// upper[i] V_{i+1}</c>. See <see cref="FdmKernels"/> for the stencils and the boundary rows.
        /// </summary>
        /// <param name="s">Spot at the nodes, <c>S_i = exp(x_i)</c>, at least 3 entries (used by the free-boundary rows).</param>
        /// <param name="dplus">Spacing to the next node, entries <c>0..n-2</c> used.</param>
        /// <param name="dminus">Spacing to the previous node, entries <c>1..n-1</c> used.</param>
        /// <param name="sigma">Volatility <c>sigma(t, S_i)</c> at the nodes of this time level, non-negative.</param>
        /// <param name="rate">Short rate of the step (continuously compounded), averaged over the step by the engines.</param>
        /// <param name="dividendYield">Continuous dividend yield of the step.</param>
        /// <param name="n">Number of nodes, at least 3.</param>
        /// <param name="dirichletLower">The first node is a Dirichlet boundary: its row is left zero.</param>
        /// <param name="dirichletUpper">The last node is a Dirichlet boundary: its row is left zero.</param>
        /// <param name="lower">Receives the sub-diagonal, <c>n</c> entries.</param>
        /// <param name="diagonal">Receives the diagonal, <c>n</c> entries.</param>
        /// <param name="upper">Receives the super-diagonal, <c>n</c> entries.</param>
        public static void AssembleOperator(double[] s, double[] dplus, double[] dminus, double[] sigma, double rate,
            double dividendYield, int n, bool dirichletLower, bool dirichletUpper,
            double[] lower, double[] diagonal, double[] upper)
        {
            var carry = rate - dividendYield;
            for (var i = 1; i < n - 1; i++)
            {
                var hm = dminus[i];
                var hp = dplus[i];
                var a = 0.5 * sigma[i] * sigma[i];
                var mu = carry - a;
                var span = hm + hp;
                lower[i] = (2.0 * a - mu * hp) / (hm * span);
                upper[i] = (2.0 * a + mu * hm) / (hp * span);
                diagonal[i] = (-2.0 * a + mu * (hp - hm)) / (hm * hp) - rate;
            }

            lower[0] = 0.0;
            if (dirichletLower)
            {
                diagonal[0] = 0.0;
                upper[0] = 0.0;
            }
            else
            {
                var c = carry * s[0] / (s[1] - s[0]);
                diagonal[0] = -c - rate;
                upper[0] = c;
            }

            upper[n - 1] = 0.0;
            if (dirichletUpper)
            {
                lower[n - 1] = 0.0;
                diagonal[n - 1] = 0.0;
            }
            else
            {
                var c = carry * s[n - 1] / (s[n - 1] - s[n - 2]);
                lower[n - 1] = -c;
                diagonal[n - 1] = c - rate;
            }
        }

        /// <summary>
        /// One step of the theta scheme, backward in time: replaces <paramref name="values"/> (the solution at the later
        /// time <c>t_hi</c>) by the solution at <c>t_hi - dt</c>, which solves
        /// <c>(I - theta dt L_new) V_new = (I + (1 - theta) dt L_old) V_old</c>. With <paramref name="theta"/> equal to 1
        /// the explicit operator is not read.
        /// </summary>
        /// <param name="dt">Time step, positive.</param>
        /// <param name="theta">Weight of the implicit operator, 0.5 (Crank-Nicolson) to 1 (implicit Euler).</param>
        /// <param name="lowerExplicit">Operator at the later time <c>t_hi</c> (from <see cref="AssembleOperator"/>); unused when <paramref name="theta"/> is 1.</param>
        /// <param name="diagonalExplicit">Diagonal of that operator.</param>
        /// <param name="upperExplicit">Super-diagonal of that operator.</param>
        /// <param name="lowerImplicit">Operator at the earlier time <c>t_hi - dt</c>; overwritten by the matrix <c>I - theta dt L</c>.</param>
        /// <param name="diagonalImplicit">Diagonal of that operator; overwritten.</param>
        /// <param name="upperImplicit">Super-diagonal of that operator; overwritten.</param>
        /// <param name="values">On entry the values at <c>t_hi</c>, on exit those at <c>t_hi - dt</c> (also when the status is not 0, undefined then).</param>
        /// <param name="rhs">Work array of <c>n</c> entries.</param>
        /// <param name="scratch">Work array of <c>n</c> entries.</param>
        /// <param name="n">Number of nodes, at least 3.</param>
        /// <param name="dirichletLower">The first node takes the value <paramref name="valueLower"/>.</param>
        /// <param name="valueLower">Boundary value at the earlier time.</param>
        /// <param name="dirichletUpper">The last node takes the value <paramref name="valueUpper"/>.</param>
        /// <param name="valueUpper">Boundary value at the earlier time.</param>
        /// <returns>0 on success, otherwise the 1-based row of a zero pivot (<see cref="TridiagonalKernels.Solve"/>).</returns>
        public static int ThetaStep(double dt, double theta,
            double[] lowerExplicit, double[] diagonalExplicit, double[] upperExplicit,
            double[] lowerImplicit, double[] diagonalImplicit, double[] upperImplicit,
            double[] values, double[] rhs, double[] scratch, int n,
            bool dirichletLower, double valueLower, bool dirichletUpper, double valueUpper)
        {
            var explicitWeight = (1.0 - theta) * dt;
            if (explicitWeight > 0.0)
            {
                TridiagonalKernels.Multiply(lowerExplicit, diagonalExplicit, upperExplicit, values, rhs, n, 0, 1);
                for (var i = 0; i < n; i++) rhs[i] = values[i] + explicitWeight * rhs[i];
            }
            else
            {
                for (var i = 0; i < n; i++) rhs[i] = values[i];
            }

            var w = theta * dt;
            for (var i = 0; i < n; i++)
            {
                lowerImplicit[i] = -w * lowerImplicit[i];
                diagonalImplicit[i] = 1.0 - w * diagonalImplicit[i];
                upperImplicit[i] = -w * upperImplicit[i];
            }

            if (dirichletLower)
            {
                diagonalImplicit[0] = 1.0;
                upperImplicit[0] = 0.0;
                rhs[0] = valueLower;
            }
            if (dirichletUpper)
            {
                diagonalImplicit[n - 1] = 1.0;
                lowerImplicit[n - 1] = 0.0;
                rhs[n - 1] = valueUpper;
            }

            return TridiagonalKernels.Solve(lowerImplicit, diagonalImplicit, upperImplicit, rhs, values, scratch, n, 0, 1);
        }

        /// <summary>
        /// Value and first two derivatives at <paramref name="xq"/> of the cubic through the four nodes around it (two on
        /// each side, shifted at the ends of the grid): the Lagrange polynomial on non-uniform nodes, so the error is
        /// <c>O(h^4)</c> for the value, <c>O(h^3)</c> for the slope and <c>O(h^2)</c> for the curvature wherever the data
        /// is smooth. The result is continuous in the data but not in <paramref name="xq"/> across a cell boundary (the
        /// stencil changes), which is immaterial at that accuracy. A point outside the grid is extrapolated by the cubic of
        /// the end stencil; callers that need another extrapolation test the range first.
        /// </summary>
        /// <param name="x">Strictly increasing nodes, at least 4.</param>
        /// <param name="v">Values at the nodes.</param>
        /// <param name="n">Number of nodes, at least 4.</param>
        /// <param name="xq">Evaluation point.</param>
        /// <param name="value">The interpolated value.</param>
        /// <param name="slope">The first derivative with respect to <c>x</c>.</param>
        /// <param name="curvature">The second derivative with respect to <c>x</c>.</param>
        public static void InterpolateCubic(double[] x, double[] v, int n, double xq,
            out double value, out double slope, out double curvature)
        {
            var lo = 0;
            var hi = n - 1;
            while (hi - lo > 1)
            {
                var mid = (lo + hi) >> 1;
                if (x[mid] <= xq) lo = mid;
                else hi = mid;
            }
            var start = lo - 1;
            if (start < 0) start = 0;
            if (start > n - 4) start = n - 4;

            value = 0.0;
            slope = 0.0;
            curvature = 0.0;
            for (var j = 0; j < 4; j++)
            {
                var xj = x[start + j];
                var denominator = 1.0;
                var numerator = 1.0;
                var d1 = 0.0;
                var d2 = 0.0;
                for (var m = 0; m < 4; m++)
                {
                    if (m == j) continue;
                    denominator *= xj - x[start + m];
                    var f = xq - x[start + m];
                    d2 = d2 * f + 2.0 * d1;
                    d1 = d1 * f + numerator;
                    numerator *= f;
                }
                var weight = v[start + j] / denominator;
                value += weight * numerator;
                slope += weight * d1;
                curvature += weight * d2;
            }
        }

        /// <summary>
        /// Applies a discrete dividend at the time level the array sits on: the stock falls from <c>S</c> to
        /// <c>S' = S (1 - proportion) - cash</c>, so the value just before the dividend date is the value just after it at
        /// the lower stock, <c>V(t-, S) = V(t+, S')</c>. Each node takes the cubic interpolation
        /// (<see cref="InterpolateCubic"/>) of the grid values at <c>ln S'</c>. Where <c>S'</c> falls below the first node (above
        /// the last one) the value is the boundary value for a Dirichlet end (a barrier: the stock has been carried through
        /// it, treated as touching it) and the linear extrapolation in <c>S</c> through the two end nodes for a free end,
        /// consistent with the zero-gamma closure; <c>S'</c> is floored at 0.
        /// </summary>
        /// <param name="s">Spot at the nodes.</param>
        /// <param name="x">Log-spot at the nodes.</param>
        /// <param name="n">Number of nodes, at least 4.</param>
        /// <param name="values">Values on the grid, replaced in place.</param>
        /// <param name="work">Work array of <c>n</c> entries.</param>
        /// <param name="cash">Cash amount, non-negative.</param>
        /// <param name="proportion">Proportional amount in <c>[0, 1)</c>; the dividend is <c>cash + proportion S</c>.</param>
        /// <param name="dirichletLower">The first node is a Dirichlet boundary.</param>
        /// <param name="dirichletUpper">The last node is a Dirichlet boundary.</param>
        public static void ApplyDividend(double[] s, double[] x, int n, double[] values, double[] work,
            double cash, double proportion, bool dirichletLower, bool dirichletUpper)
        {
            var s0 = s[0];
            var sn = s[n - 1];
            var slopeLower = (values[1] - values[0]) / (s[1] - s[0]);
            var slopeUpper = (values[n - 1] - values[n - 2]) / (s[n - 1] - s[n - 2]);
            for (var i = 0; i < n; i++)
            {
                var sNew = s[i] * (1.0 - proportion) - cash;
                if (sNew < 0.0) sNew = 0.0;
                double value;
                if (sNew <= s0)
                {
                    value = dirichletLower ? values[0] : values[0] + slopeLower * (sNew - s0);
                }
                else if (sNew >= sn)
                {
                    value = dirichletUpper ? values[n - 1] : values[n - 1] + slopeUpper * (sNew - sn);
                }
                else
                {
                    InterpolateCubic(x, values, n, Math.Log(sNew), out value, out _, out _);
                }
                work[i] = value;
            }
            for (var i = 0; i < n; i++) values[i] = work[i];
        }

        /// <summary>
        /// Early-exercise projection: <c>V_i = max(V_i, exercise_i)</c> at every node, the discrete form of the American
        /// (or, on the exercise dates only, Bermudan) right. Applied after each time step it makes the scheme first order in
        /// time for an American option, whatever the order of the step: the exercise boundary is only resolved to the
        /// time step.
        /// </summary>
        /// <param name="values">Values on the grid, replaced in place.</param>
        /// <param name="exercise">Exercise (intrinsic) value at the nodes.</param>
        /// <param name="n">Number of nodes.</param>
        public static void ProjectExercise(double[] values, double[] exercise, int n)
        {
            for (var i = 0; i < n; i++)
            {
                if (exercise[i] > values[i]) values[i] = exercise[i];
            }
        }

        /// <summary>
        /// Discrete knock-out check on one monitoring date: nodes on the knocked-out side of the barrier take the rebate
        /// (paid at that date) and the node sitting on the barrier takes the average of its value and the rebate. Hitting
        /// the barrier exactly counts as a hit (up: <c>S &gt;= H</c>, down: <c>S &lt;= H</c>), so the true value is
        /// discontinuous at <c>H</c> and the node there carries the cell average, which keeps the barrier position correct
        /// to second order on a grid with a node at <c>H</c> (Pooley, Vetzal and Forsyth, 2003). Also used with
        /// <paramref name="rebate"/> 0 to remove the value beyond a barrier.
        /// </summary>
        /// <param name="values">Values on the grid, replaced in place.</param>
        /// <param name="n">Number of nodes.</param>
        /// <param name="barrierIndex">Index of the node whose log-spot is exactly that of the barrier.</param>
        /// <param name="isUp">True for an up barrier (nodes at and above it are knocked out), false for a down barrier.</param>
        /// <param name="rebate">Value paid on a hit.</param>
        public static void ApplyKnockOut(double[] values, int n, int barrierIndex, bool isUp, double rebate)
        {
            values[barrierIndex] = 0.5 * (values[barrierIndex] + rebate);
            if (isUp)
            {
                for (var i = barrierIndex + 1; i < n; i++) values[i] = rebate;
            }
            else
            {
                for (var i = 0; i < barrierIndex; i++) values[i] = rebate;
            }
        }
    }
}
