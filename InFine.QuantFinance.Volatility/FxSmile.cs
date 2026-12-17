using System;
using System.Collections.Generic;
using System.Linq;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;

namespace InFine.QuantFinance.Volatility
{
    /// <summary>Signed call-minus-put risk reversal and market-strangle volatility spread over ATM.</summary>
    public sealed record FxWingQuote(double Delta, double RiskReversal, double MarketStrangle);
    /// <summary>Calibration residuals: volatility units for RR, domestic PV per base unit for strangles.</summary>
    public sealed record FxSmileError(double Delta, double RiskReversalError, double StranglePriceError);

    /// <summary>Single-expiry five-pillar FX smile, linear in volatility versus log strike, flat outside the wings.</summary>
    public sealed class FxSmile
    {
        private readonly double[] strikes;
        private readonly double[] vols;
        public IReadOnlyList<double> Strikes => Array.AsReadOnly(strikes);
        public IReadOnlyList<double> Volatilities => Array.AsReadOnly(vols);
        public IReadOnlyList<FxSmileError> Errors { get; private set; } = Array.Empty<FxSmileError>();
        public int Iterations { get; private set; }
        private FxSmile(double[] strikes, double[] vols) { this.strikes = strikes; this.vols = vols; }
        public double Volatility(double strike)
        {
            if (!(strike > 0) || !double.IsFinite(strike)) throw new ArgumentOutOfRangeException(nameof(strike));
            if (strike <= strikes[0]) return vols[0];
            for (var i = 1; i < strikes.Length; i++)
                if (strike <= strikes[i])
                {
                    var weight = Math.Log(strike / strikes[i - 1]) / Math.Log(strikes[i] / strikes[i - 1]);
                    return vols[i - 1] + weight * (vols[i] - vols[i - 1]);
                }
            return vols[^1];
        }
        /// <summary>Reprices ATM, 25/10 delta RR and two market strangles; throws with residuals on failure.</summary>
        public static FxSmile Calibrate(FxVanilla option, double atmVolatility, FxWingQuote wing25, FxWingQuote wing10,
            FxDeltaConvention delta = FxDeltaConvention.Spot, FxAtmConvention atm = FxAtmConvention.DeltaNeutral,
            double priceTolerance = 1e-10, int maxIterations = 100)
        {
            ArgumentNullException.ThrowIfNull(option);
            ArgumentNullException.ThrowIfNull(wing25);
            ArgumentNullException.ThrowIfNull(wing10);
            if (!(atmVolatility > 0) || !double.IsFinite(atmVolatility) || !(priceTolerance > 0) || !double.IsFinite(priceTolerance) || maxIterations < 1)
                throw new ArgumentException("Positive finite ATM volatility, tolerance and iteration budget required.");
            if (wing25.Delta != 0.25 || wing10.Delta != 0.10) throw new ArgumentException("Expected 25-delta and 10-delta quotes.");
            var wings = new[] { wing25, wing10 };
            var putMs = new double[2]; var callMs = new double[2]; var target = new double[2];
            for (var i = 0; i < 2; i++)
            {
                var q = wings[i];
                if (!double.IsFinite(q.RiskReversal) || !double.IsFinite(q.MarketStrangle)) throw new ArgumentException("Quotes must be finite.");
                var msVol = atmVolatility + q.MarketStrangle;
                putMs[i] = option.StrikeFromDelta(-q.Delta, msVol, OptionType.Put, delta);
                callMs[i] = option.StrikeFromDelta(q.Delta, msVol, OptionType.Call, delta);
                target[i] = option.Price(putMs[i], msVol, OptionType.Put) + option.Price(callMs[i], msVol, OptionType.Call);
            }
            FxSmile Build(double[] centers)
            {
                var nodes = new List<(double Strike, double Vol)> { (option.AtmStrike(atmVolatility, atm, delta), atmVolatility) };
                for (var i = 0; i < 2; i++)
                {
                    var p = centers[i] - wings[i].RiskReversal / 2;
                    var c = centers[i] + wings[i].RiskReversal / 2;
                    if (!(p > 0) || !(c > 0)) throw new ArgumentException("Wing volatility must be positive.");
                    var kp = option.StrikeFromDelta(-wings[i].Delta, p, OptionType.Put, delta);
                    var kc = option.StrikeFromDelta(wings[i].Delta, c, OptionType.Call, delta);
                    if (!(kp < nodes[0].Strike && kc > nodes[0].Strike)) throw new ArgumentException("Delta wings must bracket ATM.");
                    nodes.Add((kp, p)); nodes.Add((kc, c));
                }
                nodes.Sort((a, b) => a.Strike.CompareTo(b.Strike));
                for (var i = 1; i < nodes.Count; i++)
                    if (nodes[i].Strike <= nodes[i - 1].Strike) throw new ArgumentException("Smile strikes must be distinct.");
                return new FxSmile(nodes.Select(n => n.Strike).ToArray(), nodes.Select(n => n.Vol).ToArray());
            }
            double[] Residual(FxSmile smile) => Enumerable.Range(0, 2).Select(i =>
                option.Price(putMs[i], smile.Volatility(putMs[i]), OptionType.Put)
                + option.Price(callMs[i], smile.Volatility(callMs[i]), OptionType.Call) - target[i]).ToArray();
            static double Norm(double[] r) => Math.Max(Math.Abs(r[0]), Math.Abs(r[1]));
            var x = wings.Select(q => Math.Max(atmVolatility + q.MarketStrangle, Math.Abs(q.RiskReversal) / 2 + 0.001)).ToArray();
            var current = Build(x); var residual = Residual(current);
            for (var iteration = 0; iteration <= maxIterations; iteration++)
            {
                if (Norm(residual) <= priceTolerance)
                {
                    current.Iterations = iteration;
                    current.Errors = Array.AsReadOnly(wings.Select((q, i) =>
                    {
                        var kp = option.StrikeFromDelta(-q.Delta, x[i] - q.RiskReversal / 2, OptionType.Put, delta);
                        var kc = option.StrikeFromDelta(q.Delta, x[i] + q.RiskReversal / 2, OptionType.Call, delta);
                        return new FxSmileError(q.Delta, current.Volatility(kc) - current.Volatility(kp) - q.RiskReversal, residual[i]);
                    }).ToArray());
                    return current;
                }
                if (iteration == maxIterations) break;
                const double h = 1e-6;
                var r0 = Residual(Build(new[] { x[0] + h, x[1] }));
                var r1 = Residual(Build(new[] { x[0], x[1] + h }));
                var a = (r0[0] - residual[0]) / h; var b = (r1[0] - residual[0]) / h;
                var c = (r0[1] - residual[1]) / h; var d = (r1[1] - residual[1]) / h;
                var det = a * d - b * c;
                if (!double.IsFinite(det) || Math.Abs(det) < 1e-20) break;
                var dx0 = (d * residual[0] - b * residual[1]) / det;
                var dx1 = (a * residual[1] - c * residual[0]) / det;
                bool accepted = false;
                for (double step = 1; step >= 1.0 / 1024; step /= 2)
                {
                    var trial = new[] { x[0] - step * dx0, x[1] - step * dx1 };
                    try
                    {
                        var candidate = Build(trial); var r = Residual(candidate);
                        if (Norm(r) < Norm(residual)) { x = trial; current = candidate; residual = r; accepted = true; break; }
                    }
                    catch (ArgumentException) { /* Damping rejects infeasible trial parameters. */ }
                }
                if (!accepted) break;
            }
            throw new InvalidOperationException($"FX smile calibration failed: 25D PV error={residual[0]:G17}, 10D PV error={residual[1]:G17}; tolerance={priceTolerance:G17}.");
        }
    }
}
