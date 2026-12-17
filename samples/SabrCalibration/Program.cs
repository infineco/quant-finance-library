using System;
using System.Linq;
using InFine.QuantFinance.ClosedForm;

static SabrSmile Synthetic(VolatilityQuoteType type, double f, double t, double shift, SabrParameters truth)
{
    var strikes = Enumerable.Range(-4, 9).Select(j => f + j * 0.003).ToArray();
    var quotes = strikes.Select(k => truth.Quote(f, k, t, type, shift)).ToArray();
    return new SabrSmile(f, t, strikes, quotes, new SabrParameters(truth.Alpha * 0.8, truth.Beta, 0, 0.3));
}

var smiles = new[]
{
    Synthetic(VolatilityQuoteType.Normal, -0.005, 2, 0, new(0.009, 0, -0.35, 0.55)),
    Synthetic(VolatilityQuoteType.Lognormal, 0.03, 1, 0, new(0.04, 0.5, 0.25, 0.6)),
    Synthetic(VolatilityQuoteType.ShiftedLognormal, -0.005, 3, 0.035, new(0.09, 0.75, -0.4, 0.4))
};
var batch = new SabrBatch(smiles, tolerance: 1e-10);
batch.RunOnHost();
for (int i = 0; i < batch.Count; ++i)
{
    var fit = batch.Result(i);
    Console.WriteLine($"{smiles[i].Quotes[0].Type} {fit.Status} steps={fit.Iterations} RMS={fit.Rms:E3} {fit.Parameters}");
    if (fit.Status != SabrStatus.Converged) Environment.ExitCode = 1;
}
