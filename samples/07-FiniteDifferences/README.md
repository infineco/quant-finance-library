# 07 - Finite differences

The PDE engines of `InFine.QuantFinance.Pde`, each checked against an independent reference, and the multi-factor
Longstaff-Schwartz pricer of `InFine.QuantFinance.LongstaffSchwartz`. Nothing here loads a Hybridizer type, so the sample runs on
Apple Silicon as well.

1. **American and Bermudan puts.** `FdBlackScholesVanillaEngine` (Crank-Nicolson with Rannacher damping on a grid concentrated on the
   strike and the spot) prices European, quarterly Bermudan and American puts, next to the Black-Scholes closed form and a
   Cox-Ross-Rubinstein tree of 4000 steps written in the sample (the tree is only good to about 1e-3, which the line under the table
   shows on the European price). The second table is the American price against the number of time steps: exercise is a projection
   after each step, so the error is first order in time, halving with every doubling of the steps.
2. **Barrier options.** `FdBlackScholesBarrierEngine` against the Reiner-Rubinstein closed form (`BarrierKernels`): four continuous
   barriers within 1.2e-4. With 52 weekly monitoring dates there is no closed form; the PDE knocks out on the dates, and the
   Broadie-Glasserman-Kou shift of the barrier in the continuous formula lands within 1.3% of it (the continuous price, 2.22, is far
   off: monitoring frequency matters).
3. **Discrete dividends.** `Dividend(time, cash, proportion)` follows QuantLib's spot model: the quoted stock falls from `S` to
   `S (1 - y) - D` on the ex-date. A proportional dividend has an exact answer (Black-Scholes on `S (1 - y)`), which the PDE reproduces
   to 3e-4. A cash dividend has none in this model: the table puts the PDE next to Black-Scholes on the escrowed spot `S - D e^(-r t)`,
   a different model (the volatility applies to the quoted stock here, to the escrowed one there), so the gap is not an error. The
   dividend lifts the American put from 7.97 to 9.34 and leaves the American call at its European value to within 3e-5 (exercising
   before the ex-date is barely worth it: 3 of dividend against 2.96 of interest on the strike).
4. **Heston.** `FdHestonVanillaEngine` solves the two-dimensional PDE in `ln S` and `v` by modified Craig-Sneyd ADI. The European
   prices are compared with the Fourier-cosine price of `ClosedForm` (`Heston.Price`, 4096 terms): about 9e-4 on prices of 2.7 to
   10.4 at 100 steps x 200 x 60 nodes (a finer grid gets 8e-5, see [docs/architecture.md](../../docs/architecture.md)); delta and vega
   come with the price. The American put, for which there is no analytic reference, is given against the European one.
5. **Bermudan max call on two assets.** `MultiFactorLongstaffSchwartz` with a cubic `PolynomialBasis` in the two spots plus the
   exercise value, fitted by QR on 200,000 paths (`MultiAssetPaths.SimulateBlackScholes`, normals from `System.Random`) and
   valued on 200,000 independent ones (`Train` then `Value`). The reference is the benchmark of Broadie-Glasserman and
   Andersen-Broadie (8.08, 13.90, 21.34); the pricer is 0.03 to 0.11 below it, which is the low bias of an estimated exercise rule,
   not a sampling error (the standard errors are 0.03 to 0.04). Multi-factor Longstaff-Schwartz runs on the host only; the GPU path
   keeps the single-factor quadratic regressor.

The market data are illustrative: the numbers show how to call the library, not market levels. Every random number comes from a
seeded `System.Random`, so a run reproduces the output below.

## Run

```sh
dotnet run -c Release --project samples/07-FiniteDifferences
```

About 3 seconds (the elapsed time goes to the error stream).

## Expected output

```text
== Puts on S = 100, T = 1y, r = 5%, q = 0, vol = 25% (PDE 200 steps x 400 nodes; CRR tree 4000 steps) ==

    K    European  closed form   Bermudan     tree   American     tree  premium
   90     3.75120      3.75141    3.88314   3.8838    3.95707   3.9595   0.2059
  100     7.45869      7.45894    7.83415   7.8341    7.97103   7.9742   0.5123
  110    12.66137     12.66162   13.52231  13.5224   13.73800  13.7428   1.0766
(the tree is itself within about 1e-3 of the limit: its European price at K = 100 is 7.4583 against 7.4589)

American put K = 100 against the number of time steps (the projection makes it first order in time)
  steps  nodes      price  error vs tree
     25    400    7.94796     -2.63E-002
     50    400    7.96131     -1.29E-002
    100    400    7.96781     -6.41E-003
    200    400    7.97103     -3.20E-003
    400    400    7.97263     -1.59E-003

== Barrier options, T = 1y, K = 100, vol 25%: PDE against the Reiner-Rubinstein closed form ==

Option                           PDE  closed form      error
up-and-out call, B = 130     2.22343      2.22354 -1.10E-004
up-and-in call, B = 130     10.11244     10.11246 -1.70E-005
down-and-out put, B = 80     1.12669      1.12675 -5.77E-005
down-and-in put, B = 85      7.05408      7.05420 -1.20E-004

Discrete monitoring, 52 weekly dates: the PDE knocks out on the dates; the continuous formula with the barrier moved away by
exp(0.5826 vol sqrt(dt)) (Broadie, Glasserman and Kou) is an approximation of it, and the continuous price is a lower bound for a knock-out
Option                      discrete PDE       BGK  continuous
up-and-out call, B = 130         2.71593   2.74757     2.22354
down-and-out put, B = 80         1.43407   1.45203     1.12675

== Discrete dividends, T = 1y, K = 100, vol 25% (the stock falls from S to S (1 - y) - D on the ex-date) ==

4% proportional dividend at 6M, European call: PDE 9.95075, exact Black-Scholes on S (1 - y) 9.95102, error -2.67E-004

Cash dividend of 3 at 0.4 years: the PDE (volatility on the quoted stock) next to Black-Scholes on the escrowed spot 97.0594
(two different models, so the gap is not an error; American put and call by PDE only)
                   PDE  escrowed BS  no dividend
European call  10.67459     10.55792     12.33576
European put   8.73812      8.62146      7.45869
American call  10.67462                  12.33576
American put   9.33896                   7.97103

== Heston (v0 0.04, kappa 2, theta 0.04, xi 0.3, rho -0.7; Feller ratio 1.78), T = 1y, S = 100, r = 5%, q = 0 ==

European, modified Craig-Sneyd ADI on 100 steps x 200 x 60 nodes against the COS price (4096 terms)
    K  type        COS        ADI      error    delta     vega
   90   put    2.68596    2.68531 -6.48E-004  -0.1626   11.323
  100   put    5.51716    5.51625 -9.09E-004  -0.3081   15.687
  100  call   10.39422   10.39331 -9.07E-004   0.6919   15.687
  110  call    5.43034    5.42944 -8.95E-004   0.4965   17.079

American put (projection on the whole grid after every step) against the European one
    K   European   American   premium
   90    2.68531    2.86127   0.17596
  100    5.51625    6.02658   0.51033
  110   10.06470   11.43845   1.37375

== Bermudan call on the maximum of two assets: K = 100, T = 3y, 9 exercise dates, r = 5%, q = 10%, vol 20%, independent ==
   (Broadie-Glasserman 2004 and Andersen-Broadie 2004; cubic basis plus the exercise value; the exercise rule is fitted on 200,000 paths and
   priced on 200,000 independent ones, which makes the estimate low-biased: the standard error covers the sampling only)

   S0  reference  LS price  std error  price - ref
   90       8.08     8.048      0.028       -0.032
  100      13.90    13.790      0.034       -0.110
  110      21.34    21.276      0.040       -0.064
```
