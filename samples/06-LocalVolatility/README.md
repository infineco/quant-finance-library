# 06 - Local volatility

Dupire local volatility on a calibrated SSVI surface, priced three ways: a finite-difference PDE, a PDE with barriers and a
Monte Carlo of an autocallable.

1. **Surface and local volatility.** An SSVI surface is calibrated (`SsviCalibrator`) to synthetic smiles (four expiries, 15
   strikes each, plus or minus 0.1 volatility point of deterministic noise) and given a monotone-cubic ATM total variance
   (`SsviThetaInterpolation.MonotoneCubic`, so the local volatility has no jump at the pillars). `LocalVolatilitySurface` turns it
   into the Dupire local volatility (Gatheral's total-variance formula); the table shows it next to the implied volatility. On
   this surface the local volatility is steeper than the implied one in strike and above it in level, as it should be.
2. **European options by PDE.** `LocalVolatilities.FromSurface` plugs the surface into `FdBlackScholesVanillaEngine` as a
   `sigma(t, S)`. Under its own local volatility the model must give back the surface's prices: the PDE price is converted to a
   Black implied volatility and compared with the SSVI one (error well below a hundredth of a basis point on a 400 x 800 grid).
3. **Barrier options by PDE.** `FdBlackScholesBarrierEngine` under the local volatility and under a flat volatility equal to the
   one-year at-the-money implied volatility. The flat column is also given by the Reiner-Rubinstein closed form
   (`BarrierKernels`), which shows the PDE accuracy; the local-minus-flat column is the price of the skew (the smile
   makes the up-and-out call worth more and the down-and-out put worth less: the downside is more likely to be hit).
4. **Autocallable by Monte Carlo.** `LocalVolatilityMonteCarlo` simulates the spot on the host under the local volatility from
   Sobol normals with a Brownian bridge (the sample's `Estimator`); the first-order weak error of the Euler scheme is removed
   by the Richardson combination of two step sizes driven by the same Brownian path (`CoarsenNormals`). A 3-year note with
   annual autocall at 100% (coupon 7% a year, protection down to 60%) is priced under the local volatility and under a flat
   volatility (the three-year at-the-money implied volatility); a 2-year at-the-money call is repriced as a check (the
   local-volatility Monte Carlo must give the surface's implied volatility, the flat one the Black price).

Everything runs on the host: nothing here loads a Hybridizer type, so the whole sample runs on Apple Silicon too. For the same
Monte Carlo on a GPU (or vectorised on AVX), build a `LocalVolatilityTable` and read it with
`LocalVolatilityGrid` / `LocalVolatilityDiffusion` from `InFine.QuantFinance.Models` (see [docs/architecture.md](../../docs/architecture.md));
`LocalVolatilityMonteCarlo` reproduces that kernel to rounding (1.6e-14 in log-spot), which the coherence tests check.

The data are synthetic and the quotes illustrative; the numbers show how to call the library, not market levels. The Monte Carlo
figures are deterministic (fixed Sobol scrambling seed); the standard error is the spread of 16 replications.

## Run

```sh
dotnet run -c Release --project samples/06-LocalVolatility
```

About 6 seconds.

## Expected output

```text
== SSVI fit to noisy synthetic smiles (4 expiries, 15 strikes each, +-0.1 vol point of noise) ==

rho -0.4011 (true -0.4), eta 0.9194 (true 0.9), gamma 0.3897 (true 0.4); max |dvol| 1.21E-3, converged True
theta 0.0202 0.0451 0.0997 0.1701 (true 0.0200 0.0450 0.1000 0.1700)

== Implied volatility | Dupire local volatility, % (rows: expiry, columns: K/F) ==

     T            0.70            0.85            1.00            1.15            1.30
  0.25    28.81 | 37.7    23.72 | 27.9    19.48 | 19.6    17.84 | 17.8    18.58 | 20.8
  0.50    27.27 | 35.1    23.26 | 27.0    20.08 | 20.6    18.51 | 18.4    18.56 | 19.9
  1.00    26.69 | 33.1    23.60 | 26.7    21.23 | 21.9    19.85 | 19.7    19.45 | 19.9
  2.00    26.34 | 32.6    24.05 | 27.7    22.33 | 24.1    21.20 | 22.1    20.62 | 21.5
  3.00    27.10 | 34.1    25.22 | 29.9    23.81 | 26.9    22.83 | 25.1    22.22 | 24.2

== European options, T = 1y: PDE under the local volatility vs Black-76 at the SSVI implied volatility ==

      K  type  SSVI vol   Black-76        PDE   PDE vol  error bp
  81.21   put   24.558%    2.12936    2.12934   24.558%    -0.009
  91.36   put   22.716%    4.42677    4.42674   22.716%    -0.008
 101.51   put   21.231%    8.32763    8.32760   21.231%    -0.008
 111.66  call   20.191%    4.29887    4.29884   20.191%    -0.008
 121.81  call   19.623%    2.01007    2.01006   19.623%    -0.004

== Barrier options, T = 1y, K = 100, continuous monitoring: PDE under local volatility vs flat 21.23% (the 1y at-the-money implied volatility) ==

Option                      local vol   flat vol  flat closed form  local - flat
up-and-out call, B = 130       3.7362     2.7857            2.7857        0.9505
down-and-out put, B = 80       1.1408     1.6717            1.6717       -0.5309
down-and-in put, B = 85        7.1479     6.9167            6.9167        0.2313

== Monte Carlo (Sobol + Brownian bridge, Richardson over 216 and 108 steps): local volatility vs flat 23.81% (the 3y at-the-money implied volatility) ==

Product                                      local vol            flat vol
2y call at the forward (undisc.)       12.9234 +/-0.0028     13.7793 +/-0.0041
3y autocallable, PV per 100            94.9736 +/-0.0191     95.2594 +/-0.0116

Check: the local-volatility Monte Carlo prices the 2y at-the-money call at implied vol 22.32%, the SSVI surface says 22.33%
       the flat-volatility Monte Carlo gives 13.7793 against Black 13.7779
```
