using System.Text.Json;
using InFine.QuantFinance.Backtesting;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.Payoffs.Equity;
using InFine.QuantFinance.Volatility;

// The input contains only market data, scenarios and paths. Expected results stay in Python.
var input = JsonSerializer.Deserialize<Inputs>(File.ReadAllText(args[0]))!;
var results = new Dictionary<string, double>();
Rates(input.Rates);
foreach (var x in input.Equity)
{
    var side = (OptionType)x.Sign;
    results.Add($"digital/{x.Id}/cash", EuropeanDigital.CashOrNothing(side, x.S, x.K, x.T, x.R, x.Q, x.Vol, x.Payout));
    results.Add($"digital/{x.Id}/asset", EuropeanDigital.AssetOrNothing(side, x.S, x.K, x.T, x.R, x.Q, x.Vol));
    var price = MertonJumpDiffusion.Price(side, x.S, x.K, x.T, x.R, x.Q, x.Vol,
        new MertonJumpParameters(x.Intensity, x.JumpMean, x.JumpVol));
    if (!price.Converged) throw new ArithmeticException($"Poisson truncation failed for {x.Id}");
    results.Add($"merton/{x.Id}", price.Price);
}

foreach (var x in input.Asians)
{
    var fixings = Enumerable.Range(1, x.Paths[0].Length - 1).ToArray();
    foreach (var sign in new[] { 1, -1 })
    {
        double Payoff(double[] path) => SeasonedAsianMath.PathPayoff(path, fixings, x.Sum, x.Count, x.K, sign);
        var pairs = x.Paths.Chunk(2).Select(pair =>
            Math.Exp(-x.R * x.T) * (Payoff(pair[0]) + Payoff(pair[1])) / 2).ToArray();
        double mean = pairs.Average();
        double error = Math.Sqrt(pairs.Average(v => (v - mean) * (v - mean)) / pairs.Length);
        results.Add($"asian/{x.Id}/{sign}/price", mean);
        results.Add($"asian/{x.Id}/{sign}/se", error);
    }
}

foreach (var x in input.Strips)
{
    var today = x.Date;
    var funding = new FlatForward(today, x.R, DayCounter.Actual365Fixed);
    var dividends = new FlatForward(today, x.Q, DayCounter.Actual365Fixed);
    var forwards = new SpotForwardCurve(x.S, funding, dividends);
    var smile = new SviRawParameters(x.A, x.B, x.Rho, 0, x.Width);
    var surface = new SviVolatilitySurface(forwards, [1.0], [smile]);
    var strip = VarianceSwapReplication.Replicate(surface, 1, funding.DiscountFactor(1), x.Strikes);
    results.Add($"variance/{x.Id}", strip.FairVariance);
}

foreach (var x in input.Hedges)
{
    var hedge = new DeltaHedge((OptionType)x.Sign, x.S, x.K, x.T, x.R, 0, x.Vol, x.Fee);
    var batch = hedge.Simulate(x.Spots, x.Paths);
    for (int i = 0; i < x.Paths; i++)
    {
        results.Add($"hedge/{x.Id}/{i}/pnl", batch.Pnl[i]);
        results.Add($"hedge/{x.Id}/{i}/fees", batch.Fees[i]);
    }
}

var smiles = input.Smiles.Select(x => new SabrSmile(x.F, x.T, x.Strikes,
    x.Vols.Select(v => x.Type switch
    {
        "Normal" => VolatilityQuote.Normal(v),
        "Lognormal" => VolatilityQuote.Lognormal(v),
        "ShiftedLognormal" => VolatilityQuote.ShiftedLognormal(v, x.Shift),
        _ => throw new ArgumentException(x.Type)
    }).ToArray(), new SabrParameters(x.Alpha * 0.8, x.Beta, 0, 0.3))).ToArray();
var fits = new SabrBatch(smiles, tolerance: 1e-12);
fits.RunOnHost();
for (int i = 0; i < fits.Count; i++)
{
    var x = input.Smiles[i];
    var parameters = new SabrParameters(x.Alpha, x.Beta, x.Rho, x.Nu);
    var fit = fits.Result(i);
    if (fit.Status != SabrStatus.Converged || fit.Parameters is not { } fitted) throw new ArithmeticException($"{x.Type} fit failed: {fit.Status}");
    for (int j = 0; j < x.Strikes.Length; j++)
    {
        double Vol(SabrParameters p) => p.Quote(x.F, x.Strikes[j], x.T, smiles[i].Quotes[j].Type, x.Shift).Volatility;
        results.Add($"sabr/{x.Type}/{j}/direct", Vol(parameters));
        results.Add($"sabr/{x.Type}/{j}/refit", Vol(fitted));
    }
}
input.Lot3.Compare(results);
File.WriteAllText(args[1], JsonSerializer.Serialize(results));

void Rates(Market m)
{
    VanillaSwap Swap(int months, double rate) => VanillaSwap.FromDates(m.Date, m.Date.AddMonths(months),
        SwapConventions.EurSixMonth, fixedRate: rate, notional: m.Notional);
    QuoteCurve Curve(string label, IEnumerable<RateQuote> quotes) =>
        new(label, DayCounter.Actual365Fixed, CurveInterpolation.LogLinearDiscount, quotes);
    var discount = Curve("discount", m.Deposits.Select(p => new RateQuote($"{p.Months}M",
        new Deposit(m.Date, m.Date.AddMonths(p.Months), DayCounter.Actual360), p.Rate)));
    var projection = Curve("projection", m.Swaps.Select(p =>
        new RateQuote($"{p.Months}M", Swap(p.Months, p.Rate), p.Rate)));
    var book = m.Trades.Select(p => new QuoteRiskTrade($"{p.Months}M", projection.Label, Swap(p.Months, p.Rate).Npv));
    var risk = QuoteRiskReport.Calculate(m.Date, discount, [projection], book);
    foreach (var bucket in risk.Buckets)
        foreach (var (trade, value) in bucket.Dv01.ByTrade)
            results.Add($"dv01/{trade}/{bucket.Curve}/{bucket.Quote}", value);
    foreach (var (trade, value) in risk.Simultaneous.ByTrade)
        results.Add($"dv01/{trade}/simultaneous", value);

    var d = discount.Bootstrap(m.Date).Curve;
    var f = projection.Bootstrap(m.Date, d).Curve;
    foreach (var trade in m.Trades)
    {
        var report = SwapCashFlowReport.Create(Swap(trade.Months, trade.Rate), d, f);
        string prefix = $"swap/{trade.Months}M";
        results.Add($"{prefix}/npv", report.Npv);
        foreach (var row in report.Rows)
        {
            var c = row.Coupon;
            string key = $"{prefix}/{row.Leg}/{c.PaymentDate:yyyy-MM-dd}";
            results.Add($"{key}/accrual", c.YearFraction);
            results.Add($"{key}/rate", c.Rate);
            results.Add($"{key}/payment", row.SignedAmount);
            results.Add($"{key}/df", row.DiscountFactor);
            results.Add($"{key}/pv", row.PresentValue);
        }
    }
}

record Inputs(Market Rates, Equity[] Equity, Asian[] Asians, Strip[] Strips, Hedge[] Hedges, Smile[] Smiles, Lot3 Lot3);
record Market(DateOnly Date, double Notional, Point[] Deposits, Point[] Swaps, Point[] Trades);
record Point(int Months, double Rate);
record Equity(string Id, int Sign, double S, double K, double T, double R, double Q, double Vol,
    double Payout, double Intensity, double JumpMean, double JumpVol);
record Asian(string Id, double[][] Paths, double Sum, int Count, double K, double R, double T);
record Strip(string Id, DateOnly Date, double S, double R, double Q, double A, double B, double Rho, double Width, double[] Strikes);
record Hedge(string Id, int Sign, double S, double K, double T, double R, double Vol, double Fee, int Paths, double[] Spots);
record Smile(string Type, double F, double T, double Shift, double Alpha, double Beta, double Rho, double Nu,
    double[] Strikes, double[] Vols);
