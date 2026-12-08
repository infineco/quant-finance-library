using System;
using InFine.QuantFinance.ClosedForm;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>A reproducible book of vanilla options with different strikes, maturities, volatilities, rates and yields.</summary>
    internal sealed class BatchBook
    {
        public readonly double[] Spot, Strike, Maturity, Volatility, Rate, DividendYield;
        public readonly OptionType[] Type;
        public readonly bool[] American;

        public BatchBook(int seed, int count, bool allowAmerican = true)
        {
            var random = new System.Random(seed);
            Spot = new double[count];
            Strike = new double[count];
            Maturity = new double[count];
            Volatility = new double[count];
            Rate = new double[count];
            DividendYield = new double[count];
            Type = new OptionType[count];
            American = new bool[count];
            for (var j = 0; j < count; j++)
            {
                Spot[j] = 60.0 + 80.0 * random.NextDouble();
                Strike[j] = Spot[j] * (0.7 + 0.6 * random.NextDouble());
                Maturity[j] = 0.1 + 2.9 * random.NextDouble();
                Volatility[j] = 0.10 + 0.50 * random.NextDouble();
                Rate[j] = -0.01 + 0.07 * random.NextDouble();
                DividendYield[j] = 0.04 * random.NextDouble();
                Type[j] = random.Next(2) == 0 ? OptionType.Call : OptionType.Put;
                American[j] = allowAmerican && random.Next(2) == 0;
            }
        }

        public int Count => Spot.Length;

        public FdBlackScholesBatch CreateBatch(PdeOptions? options = null) =>
            FdBlackScholesBatch.Create(Spot, Strike, Maturity, Volatility, Rate, DividendYield, Type, American, options);

        public PdeResult PriceWithEngine(int j, PdeOptions? options)
        {
            var engine = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(Spot[j], Rate[j], DividendYield[j], Volatility[j]), options);
            return American[j] ? engine.American(Type[j], Strike[j], Maturity[j]) : engine.European(Type[j], Strike[j], Maturity[j]);
        }
    }

    /// <summary>
    /// The batched finite-difference pricer on the host: it solves the problem of <see cref="FdBlackScholesVanillaEngine"/> with
    /// the same grid and the same arithmetic (checked against the engine to rounding), and Europeans also against the
    /// Black-Scholes closed form of ClosedForm, an independent implementation. The CUDA launch is in
    /// <see cref="FdBlackScholesBatchCudaTests"/>.
    /// </summary>
    public class FdBlackScholesBatchTests
    {
        private readonly ITestOutputHelper _output;

        public FdBlackScholesBatchTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData(1, 0)]   // Crank-Nicolson with Rannacher damping (default)
        [InlineData(2, 1)]   // implicit Euler
        [InlineData(3, 2)]   // Crank-Nicolson without damping
        public void MatchesTheEngineOnTheSameGridToRounding(int seed, int variant)
        {
            // Same grid (built by the same code), same step arithmetic: the only difference is that the engine reassembles the
            // operator at every step with the rate (r dt) / dt, which differs from r in the last bit. That perturbs the
            // coefficients by 1e-16 relative and the solution by a few 1e-15 relative (measured 6.4e-14 at most on prices of up to
            // 80, so 1e-12 absolute leaves a factor of 15). Delta and gamma are the slope and curvature of a cubic through nodes
            // about 1e-2 apart in ln S and are scaled by 1/S and 1/S^2: measured 2.5e-14 and 1.0e-13 at most, 1e-11 allowed.
            var options = variant switch
            {
                1 => new PdeOptions { Scheme = PdeScheme.ImplicitEuler, TimeSteps = 60, SpaceNodes = 120 },
                2 => new PdeOptions { DampingSteps = 0, TimeSteps = 80, SpaceNodes = 150 },
                _ => new PdeOptions(),
            };
            var book = new BatchBook(seed, 120);
            var batch = book.CreateBatch(options);
            batch.RunOnHost();

            double worstPrice = 0.0, worstDelta = 0.0, worstGamma = 0.0;
            for (var j = 0; j < book.Count; j++)
            {
                var expected = book.PriceWithEngine(j, options);
                Assert.Equal(0, batch.Status[j]);
                worstPrice = Math.Max(worstPrice, Math.Abs(batch.Price[j] - expected.Price));
                worstDelta = Math.Max(worstDelta, Math.Abs(batch.Delta[j] - expected.Delta));
                worstGamma = Math.Max(worstGamma, Math.Abs(batch.Gamma[j] - expected.Gamma));
            }
            _output.WriteLine($"variant {variant}: max |batch - engine| price {worstPrice:E2}, delta {worstDelta:E2}, gamma {worstGamma:E2}");
            Assert.True(worstPrice <= 1e-12, $"max |price - engine| = {worstPrice:E3}");
            Assert.True(worstDelta <= 1e-11, $"max |delta - engine| = {worstDelta:E3}");
            Assert.True(worstGamma <= 1e-11, $"max |gamma - engine| = {worstGamma:E3}");
        }

        [Fact]
        public void EuropeansMatchTheBlackScholesClosedForm()
        {
            // 400 x 400 as in the engine's own accuracy test: its measured error is second order, about 5e-5 on a price of 10
            // and 6.5e-4 on a price of 20 with a 60% volatility. The book here has volatilities up to 60%, maturities up to
            // 3 years and prices up to about 60, so the tolerance is 1e-4 + 1e-4 of the price (a hundredth of a cent per
            // unit of notional on a price of 1), the worst case of this book uses half of it (a margin of 2).
            var book = new BatchBook(10, 150, allowAmerican: false);
            var batch = book.CreateBatch(new PdeOptions { TimeSteps = 400, SpaceNodes = 400 });
            batch.RunOnHost(0);

            double worstRelative = 0.0;
            for (var j = 0; j < book.Count; j++)
            {
                var expected = BlackScholes.Greeks(book.Type[j], book.Spot[j], book.Strike[j], book.Maturity[j], book.Rate[j],
                    book.DividendYield[j], book.Volatility[j]);
                var tolerance = 1e-4 + 1e-4 * expected.Price;
                var error = Math.Abs(batch.Price[j] - expected.Price);
                worstRelative = Math.Max(worstRelative, error / tolerance);
                Assert.True(error <= tolerance, $"option {j} {book.Type[j]}: PDE {batch.Price[j]:R}, closed form {expected.Price:R}, error {error:E3} > {tolerance:E3}");
                // Delta and gamma come from the same solution (the engine tests measure 3e-5 and 3e-6 on this grid).
                Assert.True(Math.Abs(batch.Delta[j] - expected.Delta) <= 5e-4, $"option {j} delta {batch.Delta[j]:R} vs {expected.Delta:R}");
                Assert.True(Math.Abs(batch.Gamma[j] - expected.Gamma) <= 5e-4 * Math.Max(1.0, 1.0 / book.Spot[j]), $"option {j} gamma {batch.Gamma[j]:R} vs {expected.Gamma:R}");
            }
            _output.WriteLine($"Europeans vs closed form: worst error / tolerance = {worstRelative:F3}");
            Assert.True(worstRelative < 1.0);
        }

        [Fact]
        public void AmericansAreWorthAtLeastTheEuropeanAndTheIntrinsicValue()
        {
            // Structure of the early-exercise projection, not an accuracy test: the same option priced European and American in
            // one batch. The projection can only add value (V = max(V, payoff) at each step), and the intrinsic value is a
            // lower bound up to the cubic read of the nodal values (the payoff is linear in S but not in ln S, so the cubic
            // misses it by O(h^4): 7e-9 measured, 1e-6 allowed). A put far in the money at a high rate is exercised at once:
            // its American value is its intrinsic value.
            var book = new BatchBook(20, 80, allowAmerican: false);
            var europeans = book.CreateBatch();
            europeans.RunOnHost();
            var americans = FdBlackScholesBatch.Create(book.Spot, book.Strike, book.Maturity, book.Volatility, book.Rate,
                book.DividendYield, book.Type, Array.ConvertAll(book.Spot, _ => true));
            americans.RunOnHost();

            var strictlyMore = 0;
            for (var j = 0; j < book.Count; j++)
            {
                var intrinsic = Math.Max((int)book.Type[j] * (book.Spot[j] - book.Strike[j]), 0.0);
                Assert.True(americans.Price[j] >= europeans.Price[j] - 1e-12, $"option {j}: American {americans.Price[j]:R} < European {europeans.Price[j]:R}");
                Assert.True(americans.Price[j] >= intrinsic - 1e-6, $"option {j}: American {americans.Price[j]:R} < intrinsic {intrinsic:R}");
                if (americans.Price[j] > europeans.Price[j] + 1e-6) strictlyMore++;
            }
            Assert.True(strictlyMore > 10, $"only {strictlyMore} of {book.Count} options show an early-exercise premium");

            var deep = FdBlackScholesBatch.Create(new[] { 50.0 }, new[] { 100.0 }, new[] { 2.0 }, new[] { 0.2 }, new[] { 0.08 },
                new[] { 0.0 }, new[] { OptionType.Put }, new[] { true });
            deep.RunOnHost();
            Approx.Close(50.0, deep.Price[0], 1e-6, "deep in-the-money American put");
            Approx.Close(-1.0, deep.Delta[0], 1e-6, "deep in-the-money American put delta");
        }

        [Fact]
        public void HostResultsDoNotDependOnTheNumberOfThreads()
        {
            // Every option is independent and uses its own buffers, so any partition gives bit-identical arrays.
            var book = new BatchBook(30, 64);
            var sequential = book.CreateBatch();
            sequential.RunOnHost(1);
            var parallel = book.CreateBatch();
            parallel.RunOnHost(4);
            Assert.Equal(sequential.Price, parallel.Price);
            Assert.Equal(sequential.Delta, parallel.Delta);
            Assert.Equal(sequential.Gamma, parallel.Gamma);
        }

        [Fact]
        public void InterleavedLayoutGivesTheSameResultAsContiguousBuffers()
        {
            // RunOnDevice with a host stand-in for the HybRunner wrapper: the kernel core runs on the interleaved arrays a device
            // run uses (option j at offset j, stride count), against RunOnHost, which copies each grid into contiguous buffers
            // (offset 0, stride 1): only the indexing differs, so the results are bit-identical.
            var book = new BatchBook(40, 37);
            var host = book.CreateBatch();
            host.RunOnHost();

            var interleaved = book.CreateBatch();
            interleaved.RunOnDevice(new HostInterleavedKernels());
            Assert.Equal(host.Price, interleaved.Price);
            Assert.Equal(host.Delta, interleaved.Delta);
            Assert.Equal(host.Gamma, interleaved.Gamma);
            Assert.All(interleaved.Status, status => Assert.Equal(0, status));
        }

        [Fact]
        public void OptionsOfDifferentMaturityAndStyleShareOneBatch()
        {
            // A single-option batch gives the same answer as inside a larger one: no coupling between systems.
            var book = new BatchBook(50, 20);
            var all = book.CreateBatch();
            all.RunOnHost();
            for (var j = 0; j < book.Count; j += 7)
            {
                var alone = FdBlackScholesBatch.Create(new[] { book.Spot[j] }, new[] { book.Strike[j] }, new[] { book.Maturity[j] },
                    new[] { book.Volatility[j] }, new[] { book.Rate[j] }, new[] { book.DividendYield[j] }, new[] { book.Type[j] },
                    new[] { book.American[j] });
                alone.RunOnHost();
                Assert.Equal(all.Price[j], alone.Price[0]);
            }
        }

        [Fact]
        public void ZeroVolatilityBehavesLikeTheEngine()
        {
            // A degenerate input (sigma = 0: a pure transport equation on a narrow default domain) is not a case the scheme is
            // designed for; the batch must still not diverge from the engine on it, and report a status instead of throwing.
            var batch = FdBlackScholesBatch.Create(new[] { 100.0 }, new[] { 100.0 }, new[] { 1.0 }, new[] { 0.0 }, new[] { 0.05 },
                new[] { 0.0 }, new[] { OptionType.Call }, new[] { false });
            batch.RunOnHost();
            var expected = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(100.0, 0.05, 0.0, 0.0)).European(OptionType.Call, 100.0, 1.0);
            Assert.Equal(0, batch.Status[0]);
            Approx.Close(expected.Price, batch.Price[0], 1e-12, "price at zero volatility");
        }

        [Fact]
        public void ValidatesItsInput()
        {
            double[] one = { 1.0 };
            double[] hundred = { 100.0 };
            OptionType[] call = { OptionType.Call };
            bool[] european = { false };
            Assert.Throws<ArgumentNullException>(() => FdBlackScholesBatch.Create(null!, hundred, one, one, one, one, call, european));
            Assert.Throws<ArgumentException>(() => FdBlackScholesBatch.Create(new double[0], new double[0], new double[0], new double[0], new double[0], new double[0], new OptionType[0], new bool[0]));
            Assert.Throws<ArgumentException>(() => FdBlackScholesBatch.Create(hundred, hundred, new[] { 1.0, 2.0 }, one, one, one, call, european));
            Assert.Throws<ArgumentOutOfRangeException>(() => FdBlackScholesBatch.Create(hundred, hundred, new[] { -1.0 }, one, one, one, call, european));
            Assert.Throws<ArgumentOutOfRangeException>(() => FdBlackScholesBatch.Create(new[] { 0.0 }, hundred, one, one, one, one, call, european));
            Assert.Throws<ArgumentOutOfRangeException>(() => FdBlackScholesBatch.Create(hundred, new[] { double.NaN }, one, one, one, one, call, european));
            Assert.Throws<ArgumentOutOfRangeException>(() => FdBlackScholesBatch.Create(hundred, hundred, one, new[] { -0.2 }, one, one, call, european));
            Assert.Throws<ArgumentOutOfRangeException>(() => FdBlackScholesBatch.Create(hundred, hundred, one, one, new[] { double.PositiveInfinity }, one, call, european));
            Assert.Throws<ArgumentOutOfRangeException>(() => FdBlackScholesBatch.Create(hundred, hundred, one, one, one, one, new[] { (OptionType)0 }, european));
            Assert.Throws<ArgumentOutOfRangeException>(() => FdBlackScholesBatch.Create(hundred, hundred, one, one, one, one, call, european, new PdeOptions { SpaceNodes = 4 }));
            // A user domain that excludes the spot is reported with the option index.
            var e = Assert.Throws<ArgumentException>(() => FdBlackScholesBatch.Create(hundred, hundred, one, new[] { 0.2 }, one, one, call, european, new PdeOptions { MaxSpot = 90.0 }));
            Assert.Contains("Option 0", e.Message);
        }
    }

    /// <summary>
    /// Stands in for the <c>HybRunner</c> wrapper of <see cref="FdBlackScholesBatchKernels"/> on a machine without Hybridizer: the
    /// same <c>Price</c> signature and the same loop over options, calling the kernel core with the interleaved layout
    /// (option <c>j</c> at offset <c>j</c>, stride <c>optionCount</c>) that <see cref="FdBlackScholesBatch.RunOnDevice"/> prepares.
    /// Public because <c>RunOnDevice</c> binds to it dynamically from another assembly.
    /// </summary>
    public sealed class HostInterleavedKernels
    {
        public void Price(int optionCount,
            int[] sign, double[] spot, double[] strike, double[] maturity, double[] volatility, double[] rate,
            double[] dividendYield, int[] american,
            int timeSteps, int dampingSteps, double theta, int nodeCount,
            double[] x, double[] s, double[] dplus, double[] dminus,
            double[] lowerExplicit, double[] diagonalExplicit, double[] upperExplicit,
            double[] lowerImplicit, double[] diagonalImplicit, double[] upperImplicit,
            double[] values, double[] rhs, double[] scratch, double[] exercise,
            double[] price, double[] delta, double[] gamma, int[] status)
        {
            for (var j = 0; j < optionCount; j++)
            {
                status[j] = FdBlackScholesBatchKernels.PriceOption(j, sign, spot, strike, maturity, volatility, rate, dividendYield,
                    american, timeSteps, dampingSteps, theta, nodeCount, x, s, dplus, dminus,
                    lowerExplicit, diagonalExplicit, upperExplicit, lowerImplicit, diagonalImplicit, upperImplicit,
                    values, rhs, scratch, exercise, j, optionCount, price, delta, gamma);
            }
        }
    }
}
