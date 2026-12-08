using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using InFine.QuantFinance.Numerics;

namespace InFine.QuantFinance.QuantLibParity
{
    /// <summary>Finite-difference grids (<c>Fdm1dMesher.Uniform</c> and <c>Concentrating</c>), node by node.</summary>
    internal static class MesherArea
    {
        public static void Run(AreaArgs args)
        {
            var inp = JsonDocument.Parse(File.ReadAllText(args.InputsPath)).RootElement;
            var grids = new List<object>();
            foreach (var c in inp.GetProperty("cases").EnumerateArray())
            {
                double start = c.GetProperty("start").GetDouble(), end = c.GetProperty("end").GetDouble();
                int size = c.GetProperty("size").GetInt32();
                try
                {
                    Fdm1dMesher mesher = c.GetProperty("kind").GetString() == "uniform"
                        ? Fdm1dMesher.Uniform(start, end, size)
                        : Fdm1dMesher.Concentrating(start, end, size, c.GetProperty("point").GetDouble(),
                            c.GetProperty("density").GetDouble(), c.GetProperty("requirePoint").GetBoolean());
                    grids.Add(new { locations = mesher.Locations.ToArray(), error = (string)null });
                }
                catch (ArgumentException e)
                {
                    // Reported as a row that cannot match QuantLib (which never throws), not hidden.
                    grids.Add(new { locations = (double[])null, error = e.GetType().Name + ": " + e.Message });
                }
            }
            File.WriteAllText(args.OutputPath, JsonSerializer.Serialize(new { grids }));
        }
    }
}
