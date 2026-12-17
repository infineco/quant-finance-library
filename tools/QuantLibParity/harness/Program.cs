using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>
    /// Entry point of the InFine side of the QuantLib parity tool.
    /// Usage: <c>QuantLibParity.Harness &lt;area&gt; &lt;output.json&gt; [inputs.json] [--skip-ls]</c>.
    /// The Python driver (tools/QuantLibParity/run.py) calls it once per area; <c>inputs.json</c> is written by the Python
    /// side for the areas whose cases are generated there (models, misc, overnight).
    /// </summary>
    internal static class Program
    {
        private static readonly Dictionary<string, Action<AreaArgs>> Areas = new Dictionary<string, Action<AreaArgs>>
        {
            ["closedform"] = ClosedFormArea.Run,
            ["digitals"] = EuropeanDigitalsArea.Run,
            ["market"] = MarketArea.Run,
            ["overnight"] = OvernightArea.Run,
            ["ois"] = OisArea.Run,
            ["multicurve"] = MulticurveArea.Run,
            ["models"] = ModelsArea.Run,
            ["misc"] = MiscArea.Run,
            ["mesher"] = MesherArea.Run,
            ["localvol"] = LocalVolArea.Run,
            ["ratesvol"] = RatesVolArea.Run,
            ["sabr"] = SabrArea.Run,
            ["pde"] = PdeArea.Run,
            ["hwdual"] = HwDualArea.Run,
        };

        private static int Main(string[] args)
        {
            string[] positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
            if (positional.Length < 2 || !Areas.TryGetValue(positional[0], out Action<AreaArgs> run))
            {
                Console.Error.WriteLine("usage: QuantLibParity.Harness <" + string.Join("|", Areas.Keys) +
                                        "> <output.json> [inputs.json] [--skip-ls]");
                return 2;
            }
            var area = new AreaArgs(positional[1], positional.Length > 2 ? positional[2] : null, args.Contains("--skip-ls"));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(area.OutputPath)));
            run(area);
            Console.WriteLine("wrote " + area.OutputPath);
            return 0;
        }
    }

    /// <summary>Arguments shared by every area harness.</summary>
    internal sealed class AreaArgs
    {
        public AreaArgs(string outputPath, string inputsPath, bool skipLongstaffSchwartz)
        {
            OutputPath = outputPath;
            InputsPath = inputsPath;
            SkipLongstaffSchwartz = skipLongstaffSchwartz;
        }

        /// <summary>Where the area writes its JSON result.</summary>
        public string OutputPath { get; }

        /// <summary>Inputs written by the Python side, or null for the areas that define their cases here.</summary>
        public string InputsPath { get; }

        /// <summary>True when the Longstaff-Schwartz cases must not run (arm64 host or explicit request).</summary>
        public bool SkipLongstaffSchwartz { get; }
    }
}
