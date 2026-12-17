# European options under Merton jump diffusion

The `InFine.QuantFinance.ClosedForm` API uses spot, strike, years to expiry, continuous
rate and dividend yield, and annual diffusion volatility in the same order as
`BlackScholes.Price`. Independent jumps arrive at annual intensity λ. A jump
multiplies spot by exp(Y), with Y normal of mean μ and standard deviation δ **per jump**.

```csharp
var jumps = new MertonJumpParameters(1.7, -0.14, 0.28);
var result = MertonJumpDiffusion.Price(OptionType.Call, 100, 100, 0.5,
    0.03, 0.01, 0.16, jumps, tolerance: 1e-13, maxTerms: 16384);
if (!result.Converged)
    throw new InvalidOperationException($"Increase the term budget (tail <= {result.TailBound}).");
double premium = result.Price;
```

All inputs must be finite. Only rates, yield and log mean can be negative.
The compensator must be representable, both Poisson means must be at most
Int32.MaxValue, the tolerance must lie strictly between zero and one and the term
budget must be positive. Use market scales where discounting, carry and variances
are representable in double precision. Zero intensity, no jump displacement,
expiry and zero spot or strike take the Black-Scholes path.

## Compensation and accuracy

Write a = μ + δ²/2 and m = λT. The annual drift deduction
`jumps.Compensator` is λ expm1(a). Conditional on n jumps the forward is
F exp(n a − m expm1(a)), with F = S exp((r − q)T), and total log variance is
σ²T + nδ². Averaging over n restores F. Multiplying a Poisson(m) weight by
the conditional forward adjustment gives a Poisson(m exp(a)) weight exactly.
The asset leg uses this second distribution and the strike leg uses the first.
This avoids exponentiating a large conditional forward or dropping a significant
part of the asset leg when jumps are rare and large.

Each leg starts at its own mode with unit weight and recurs towards the larger
remaining tail. Beyond each endpoint the ratios decrease, so geometric series
bound the missing mass. For retained weight W and upper bound B on discarded
weight, B/(W+B) bounds the omitted probability. Normalizing the retained weights
changes an expectation of a number in [0,1] by at most this probability.
`TailBound` is the larger bound and `Terms` the larger number of counts used.
The absolute price truncation error is bounded by

```text
(S exp(-qT) + K exp(-rT)) * TailBound
```

This excludes roundoff and gives no relative accuracy guarantee for tiny premiums.
The price is floored at discounted intrinsic value. On budget exhaustion the API
returns the current estimate with `Converged == false`. Increase `maxTerms` and
retry before using such rows. The defaults are shown in the example.

## Batch and verification

The managed `Price` overload takes equal-length arrays for the seven market
arguments, one jump law and shared controls. It returns one `MertonPrice` per row.
For prevalidated arrays on x64 call the following entry point directly on the CPU
or via `runner.Wrap(new MertonJumpKernels())` on CUDA.

```csharp
MertonJumpKernels.PriceArray(count, prices, terms, tailBounds, signs,
    spots, strikes, maturities, rates, dividendYields, sigmas,
    jumps.Intensity, jumps.LogMean, jumps.LogVolatility, tolerance, maxTerms);
```

Use distinct buffers of at least count elements. Terms and signs (+1 call, −1 put)
are int arrays and all other arrays are doubles. For benchmark comparisons use
the same arrays, tolerances and caps on both sides. Check each tail bound against
tolerance and each price against the scalar reference before timing.
`MertonJumpBatchTests` exercises 1,027 rows including expiry, very short maturities,
zero diffusion and up to 3,000 expected jumps. Its CUDA gate allows absolute
error of 2e-12 times spot for device math and accumulation. Native tests report
missing prerequisites through the test support attributes. See [GPU CI](gpu-ci.md).

```sh
dotnet run -c Release --project samples/MertonSmile
dotnet test InFine.QuantFinance.ClosedForm.Tests -c Release --filter FullyQualifiedName~MertonJump
.venv/bin/python tools/QuantLibParity/run.py --area closedform
```

The sample prints Black-Scholes implied volatilities for eleven strikes. The tests
include Fourier quadrature of the compound Poisson exponent, independent of the
count recurrence. The [parity tool](../tools/QuantLibParity/README.md) sums
QuantLib conditional Black prices from count zero with high-precision weights.
