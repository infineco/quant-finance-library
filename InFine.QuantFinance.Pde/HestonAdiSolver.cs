using System;
using InFine.QuantFinance.Numerics;

namespace InFine.QuantFinance.Pde
{
    /// <summary>
    /// One ADI time step of the Heston equation on a tensor grid, with every work array allocated once in the constructor
    /// (a step allocates nothing) and the implicit sweeps done by <see cref="TridiagonalKernels"/>.
    /// <para>
    /// <b>Equation.</b> With <c>x = ln S</c> and the time to maturity <c>tau</c>, the value solves
    /// <c>u_tau = F(u) = F0 + F1 + F2</c> where
    /// <c>F0 u = rho xi v u_xv</c>, <c>F1 u = v/2 u_xx + (r - q - v/2) u_x - r/2 u</c> and
    /// <c>F2 u = xi^2 v / 2 u_vv + kappa (theta - v) u_v - r/2 u</c>.
    /// </para>
    /// <para>
    /// <b>Layout.</b> Node <c>(i, j)</c> (spot index <c>i</c>, variance index <c>j</c>) is at <c>j * nx + i</c>, so each
    /// <c>x</c>-line is contiguous (offset <c>j nx</c>, stride 1) and each <c>v</c>-line is strided (offset <c>i</c>, stride
    /// <c>nx</c>), the two layouts the tridiagonal kernels support.
    /// </para>
    /// <para>
    /// <b>Space.</b> Three-point non-uniform stencils as in <see cref="FdmKernels"/>. Ends of the spot axis: the value is
    /// linear in <c>S</c> (zero gamma), so <c>u_x = S u_S</c> with the slope of the segment to the neighbour and the row is
    /// <c>(r - q) u_x - r/2 u</c>, as in the one-dimensional engines. Ends of the variance axis (as in QuantLib's
    /// <c>FdmHestonOp</c>): at <c>v = 0</c> the diffusion vanishes and the row is the convection-reaction equation
    /// <c>kappa theta u_v - r/2 u</c> (+ the spot terms) with the forward two-point difference, which is the upwind one since the
    /// drift <c>kappa theta</c> is non-negative; at the upper end the second derivative is dropped (linear in <c>v</c>) and the
    /// backward difference is used for the (negative) drift. In the interior the drift term of <c>F2</c> is centred when that
    /// keeps the off-diagonals non-negative (cell Peclet number at most 2) and upwinded otherwise, which happens near
    /// <c>v = 0</c> when the Feller condition is violated: it keeps the implicit matrices M-matrices there. The mixed
    /// derivative uses central differences in both directions (one-sided at the ends of <c>v</c>; it carries the factor
    /// <c>v</c>, which vanishes at 0).
    /// </para>
    /// </summary>
    internal sealed class HestonAdiSolver
    {
        private readonly int _nx;
        private readonly int _nv;
        private readonly int _n;
        private readonly double[] _v;
        private readonly double _kappa;
        private readonly double _theta;
        private readonly double _xi;
        private readonly double _rho;

        // spot-direction stencils (per i): first derivative in x (S-slope rows at the ends) and second derivative (zero at the ends)
        private readonly double[] _dxLo, _dxDi, _dxUp, _d2xLo, _d2xDi, _d2xUp;

        // variance-direction stencils (per j): central first derivative (mixed term) and F2 without its reaction term
        private readonly double[] _dvLo, _dvDi, _dvUp, _gvLo, _gvDi, _gvUp;

        // per-step operators: F1 (n entries) and the implicit matrices I - w F1, I - w F2 (n entries, v matrix repeated per line)
        private readonly double[] _xLo, _xDi, _xUp, _xiLo, _xiDi, _xiUp, _viLo, _viDi, _viUp;

        // work arrays
        private readonly double[] _f0u, _f1u, _f2u, _f0y, _f1y, _f2y, _y0, _y1, _y2, _rhs, _w, _scratch;

        private double _halfRate;

        public HestonAdiSolver(PdeGrid xGrid, PdeGrid vGrid, double kappa, double theta, double xi, double rho)
        {
            _nx = xGrid.Size;
            _nv = vGrid.Size;
            _n = _nx * _nv;
            _v = (double[])vGrid.X.Clone();
            _kappa = kappa;
            _theta = theta;
            _xi = xi;
            _rho = rho;

            _dxLo = new double[_nx]; _dxDi = new double[_nx]; _dxUp = new double[_nx];
            _d2xLo = new double[_nx]; _d2xDi = new double[_nx]; _d2xUp = new double[_nx];
            BuildSpotStencils(xGrid);
            _dvLo = new double[_nv]; _dvDi = new double[_nv]; _dvUp = new double[_nv];
            _gvLo = new double[_nv]; _gvDi = new double[_nv]; _gvUp = new double[_nv];
            BuildVarianceStencils(vGrid);

            _xLo = new double[_n]; _xDi = new double[_n]; _xUp = new double[_n];
            _xiLo = new double[_n]; _xiDi = new double[_n]; _xiUp = new double[_n];
            _viLo = new double[_n]; _viDi = new double[_n]; _viUp = new double[_n];
            _f0u = new double[_n]; _f1u = new double[_n]; _f2u = new double[_n];
            _f0y = new double[_n]; _f1y = new double[_n]; _f2y = new double[_n];
            _y0 = new double[_n]; _y1 = new double[_n]; _y2 = new double[_n];
            _rhs = new double[_n]; _w = new double[_n]; _scratch = new double[_n];
        }

        private void BuildSpotStencils(PdeGrid grid)
        {
            var n = _nx;
            for (var i = 1; i < n - 1; i++)
            {
                var hm = grid.Dm[i];
                var hp = grid.Dp[i];
                var span = hm + hp;
                _dxLo[i] = -hp / (hm * span);
                _dxDi[i] = (hp - hm) / (hm * hp);
                _dxUp[i] = hm / (hp * span);
                _d2xLo[i] = 2.0 / (hm * span);
                _d2xDi[i] = -2.0 / (hm * hp);
                _d2xUp[i] = 2.0 / (hp * span);
            }
            var c0 = grid.S[0] / (grid.S[1] - grid.S[0]);
            _dxDi[0] = -c0;
            _dxUp[0] = c0;
            var c1 = grid.S[n - 1] / (grid.S[n - 1] - grid.S[n - 2]);
            _dxLo[n - 1] = -c1;
            _dxDi[n - 1] = c1;
        }

        private void BuildVarianceStencils(PdeGrid grid)
        {
            var n = _nv;
            var h0 = grid.Dp[0];
            _dvDi[0] = -1.0 / h0;
            _dvUp[0] = 1.0 / h0;
            var hl = grid.Dm[n - 1];
            _dvLo[n - 1] = -1.0 / hl;
            _dvDi[n - 1] = 1.0 / hl;

            var halfXi2 = 0.5 * _xi * _xi;
            // lower end: forward difference for the drift kappa theta >= 0, diffusion halfXi2 * v = 0 there
            var drift0 = _kappa * (_theta - _v[0]);
            _gvDi[0] = -drift0 / h0;
            _gvUp[0] = drift0 / h0;
            // upper end: backward difference, no second derivative
            var driftN = _kappa * (_theta - _v[n - 1]);
            _gvLo[n - 1] = -driftN / hl;
            _gvDi[n - 1] = driftN / hl;

            for (var j = 1; j < n - 1; j++)
            {
                var hm = grid.Dm[j];
                var hp = grid.Dp[j];
                var span = hm + hp;
                var c1m = -hp / (hm * span);
                var c1c = (hp - hm) / (hm * hp);
                var c1p = hm / (hp * span);
                _dvLo[j] = c1m;
                _dvDi[j] = c1c;
                _dvUp[j] = c1p;

                var c2m = 2.0 / (hm * span);
                var c2c = -2.0 / (hm * hp);
                var c2p = 2.0 / (hp * span);
                var a = halfXi2 * _v[j];
                var drift = _kappa * (_theta - _v[j]);
                var low = a * c2m + drift * c1m;
                var up = a * c2p + drift * c1p;
                if (low >= 0.0 && up >= 0.0)
                {
                    _gvLo[j] = low;
                    _gvDi[j] = a * c2c + drift * c1c;
                    _gvUp[j] = up;
                }
                else if (drift >= 0.0)
                {
                    _gvLo[j] = a * c2m;
                    _gvDi[j] = a * c2c - drift / hp;
                    _gvUp[j] = a * c2p + drift / hp;
                }
                else
                {
                    _gvLo[j] = a * c2m - drift / hm;
                    _gvDi[j] = a * c2c + drift / hm;
                    _gvUp[j] = a * c2p;
                }
            }
        }

        /// <summary>
        /// Advances <paramref name="u"/> from time-to-maturity <c>tau</c> to <c>tau + dt</c> with constant rate and yield over
        /// the step. <paramref name="scheme"/> and <paramref name="theta"/> as in <see cref="FdHestonOptions"/>.
        /// </summary>
        public void Step(double dt, double rate, double dividendYield, HestonAdiScheme scheme, double theta, double[] u)
        {
            Assemble(dt * theta, rate, dividendYield);
            var w = dt * theta;

            ApplyF0(u, _f0u);
            ApplyF1(u, _f1u);
            ApplyF2(u, _f2u);
            for (var k = 0; k < _n; k++) _y0[k] = u[k] + dt * (_f0u[k] + _f1u[k] + _f2u[k]);

            // predictor: the two implicit corrections around F1(u), F2(u)
            for (var k = 0; k < _n; k++) _rhs[k] = _y0[k] - w * _f1u[k];
            SolveSpot(_rhs, _y1);
            for (var k = 0; k < _n; k++) _rhs[k] = _y1[k] - w * _f2u[k];
            SolveVariance(_rhs, _y2);

            switch (scheme)
            {
                case HestonAdiScheme.Douglas:
                    Array.Copy(_y2, u, _n);
                    return;

                case HestonAdiScheme.CraigSneyd:
                    ApplyF0(_y2, _f0y);
                    for (var k = 0; k < _n; k++) _w[k] = _y0[k] + 0.5 * dt * (_f0y[k] - _f0u[k]);
                    for (var k = 0; k < _n; k++) _rhs[k] = _w[k] - w * _f1u[k];
                    SolveSpot(_rhs, _y1);
                    for (var k = 0; k < _n; k++) _rhs[k] = _y1[k] - w * _f2u[k];
                    SolveVariance(_rhs, u);
                    return;

                case HestonAdiScheme.ModifiedCraigSneyd:
                    ApplyF0(_y2, _f0y);
                    ApplyF1(_y2, _f1y);
                    ApplyF2(_y2, _f2y);
                    for (var k = 0; k < _n; k++)
                    {
                        var difference = (_f0y[k] + _f1y[k] + _f2y[k]) - (_f0u[k] + _f1u[k] + _f2u[k]);
                        _w[k] = _y0[k] + w * (_f0y[k] - _f0u[k]) + (0.5 - theta) * dt * difference;
                    }
                    for (var k = 0; k < _n; k++) _rhs[k] = _w[k] - w * _f1u[k];
                    SolveSpot(_rhs, _y1);
                    for (var k = 0; k < _n; k++) _rhs[k] = _y1[k] - w * _f2u[k];
                    SolveVariance(_rhs, u);
                    return;

                default: // Hundsdorfer-Verwer
                    ApplyF0(_y2, _f0y);
                    ApplyF1(_y2, _f1y);
                    ApplyF2(_y2, _f2y);
                    for (var k = 0; k < _n; k++)
                    {
                        var difference = (_f0y[k] + _f1y[k] + _f2y[k]) - (_f0u[k] + _f1u[k] + _f2u[k]);
                        _w[k] = _y0[k] + 0.5 * dt * difference;
                    }
                    for (var k = 0; k < _n; k++) _rhs[k] = _w[k] - w * _f1y[k];
                    SolveSpot(_rhs, _y1);
                    for (var k = 0; k < _n; k++) _rhs[k] = _y1[k] - w * _f2y[k];
                    SolveVariance(_rhs, u);
                    return;
            }
        }

        /// <summary>Builds F1 for the rates of the step and the implicit matrices <c>I - w F1</c>, <c>I - w F2</c>.</summary>
        private void Assemble(double w, double rate, double dividendYield)
        {
            var carry = rate - dividendYield;
            _halfRate = 0.5 * rate;
            var nx = _nx;
            for (var j = 0; j < _nv; j++)
            {
                var a = 0.5 * _v[j];
                var mu = carry - a;
                var k = j * nx;
                _xLo[k] = 0.0;
                _xDi[k] = carry * _dxDi[0] - _halfRate;
                _xUp[k] = carry * _dxUp[0];
                for (var i = 1; i < nx - 1; i++)
                {
                    _xLo[k + i] = a * _d2xLo[i] + mu * _dxLo[i];
                    _xDi[k + i] = a * _d2xDi[i] + mu * _dxDi[i] - _halfRate;
                    _xUp[k + i] = a * _d2xUp[i] + mu * _dxUp[i];
                }
                var last = k + nx - 1;
                _xLo[last] = carry * _dxLo[nx - 1];
                _xDi[last] = carry * _dxDi[nx - 1] - _halfRate;
                _xUp[last] = 0.0;
            }
            for (var k = 0; k < _n; k++)
            {
                _xiLo[k] = -w * _xLo[k];
                _xiDi[k] = 1.0 - w * _xDi[k];
                _xiUp[k] = -w * _xUp[k];
            }
            for (var j = 0; j < _nv; j++)
            {
                var lo = -w * _gvLo[j];
                var di = 1.0 - w * (_gvDi[j] - _halfRate);
                var up = -w * _gvUp[j];
                var k = j * nx;
                for (var i = 0; i < nx; i++)
                {
                    _viLo[k + i] = lo;
                    _viDi[k + i] = di;
                    _viUp[k + i] = up;
                }
            }
        }

        private void ApplyF0(double[] src, double[] dst)
        {
            var nx = _nx;
            // dst temporarily holds D_x src, then the mixed term
            for (var j = 0; j < _nv; j++)
            {
                var k = j * nx;
                dst[k] = _dxDi[0] * src[k] + _dxUp[0] * src[k + 1];
                for (var i = 1; i < nx - 1; i++)
                    dst[k + i] = _dxLo[i] * src[k + i - 1] + _dxDi[i] * src[k + i] + _dxUp[i] * src[k + i + 1];
                dst[k + nx - 1] = _dxLo[nx - 1] * src[k + nx - 2] + _dxDi[nx - 1] * src[k + nx - 1];
            }
            // D_v of that, scaled by rho xi v_j; row j needs rows j - 1 and j + 1 of the D_x result, so go in place with two saved rows
            var previous = _scratch; // two row buffers: [0, nx) and [nx, 2 nx)
            var rowPrevious = 0;
            var rowCurrent = nx;
            for (var j = 0; j < _nv; j++)
            {
                var k = j * nx;
                for (var i = 0; i < nx; i++) previous[rowCurrent + i] = dst[k + i];
                var c = _rho * _xi * _v[j];
                if (j == 0)
                {
                    for (var i = 0; i < nx; i++)
                        dst[k + i] = c * (_dvDi[0] * previous[rowCurrent + i] + _dvUp[0] * dst[k + nx + i]);
                }
                else if (j == _nv - 1)
                {
                    for (var i = 0; i < nx; i++)
                        dst[k + i] = c * (_dvLo[j] * previous[rowPrevious + i] + _dvDi[j] * previous[rowCurrent + i]);
                }
                else
                {
                    for (var i = 0; i < nx; i++)
                        dst[k + i] = c * (_dvLo[j] * previous[rowPrevious + i] + _dvDi[j] * previous[rowCurrent + i] + _dvUp[j] * dst[k + nx + i]);
                }
                var swap = rowPrevious;
                rowPrevious = rowCurrent;
                rowCurrent = swap;
            }
        }

        private void ApplyF1(double[] src, double[] dst)
        {
            for (var j = 0; j < _nv; j++)
                TridiagonalKernels.Multiply(_xLo, _xDi, _xUp, src, dst, _nx, j * _nx, 1);
        }

        private void ApplyF2(double[] src, double[] dst)
        {
            var nx = _nx;
            for (var j = 0; j < _nv; j++)
            {
                var k = j * nx;
                var di = _gvDi[j] - _halfRate;
                if (j == 0)
                {
                    for (var i = 0; i < nx; i++) dst[k + i] = di * src[k + i] + _gvUp[j] * src[k + nx + i];
                }
                else if (j == _nv - 1)
                {
                    for (var i = 0; i < nx; i++) dst[k + i] = _gvLo[j] * src[k - nx + i] + di * src[k + i];
                }
                else
                {
                    for (var i = 0; i < nx; i++)
                        dst[k + i] = _gvLo[j] * src[k - nx + i] + di * src[k + i] + _gvUp[j] * src[k + nx + i];
                }
            }
        }

        private void SolveSpot(double[] rhs, double[] solution)
        {
            for (var j = 0; j < _nv; j++)
            {
                var status = TridiagonalKernels.Solve(_xiLo, _xiDi, _xiUp, rhs, solution, _scratch, _nx, j * _nx, 1);
                if (status != 0) throw Singular("spot", j, status);
            }
        }

        private void SolveVariance(double[] rhs, double[] solution)
        {
            for (var i = 0; i < _nx; i++)
            {
                var status = TridiagonalKernels.Solve(_viLo, _viDi, _viUp, rhs, solution, _scratch, _nv, i, _nx);
                if (status != 0) throw Singular("variance", i, status);
            }
        }

        private static InvalidOperationException Singular(string direction, int line, int status) =>
            new InvalidOperationException($"The Heston finite-difference system is singular in the {direction} direction (line {line}, row {status - 1}); check the parameters and the grid.");
    }
}
