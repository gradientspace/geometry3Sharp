using System.Collections.Generic;
using System.Linq;
using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// Scenario S7 (#1786): two DGMs (before and after an excavation) made into certified TINs, the cut and fill volumes between them, the
    /// crests of the TIN after, and a safety line at a distance from the longest crest. Each step's output is the next step's input.
    /// </summary>
    public static class TerrainPipelineExample
    {
        public struct Result
        {
            public DMesh3 TinBefore, TinAfter;
            public TerrainVolumeDifference Volume;
            public List<Vector3d> Crest;
            public TerrainSafetyLines Safety;
        }

        /// <summary> epsilon: the TINs' vertical error; safetyDistance: of the line from the longest crest (Horizontal mode) </summary>
        public static Result Run(HeightGrid before, HeightGrid after, double epsilon, double safetyDistance)
        {
            var r = new Result();
            var tinBefore = new TerrainGridTin { Grid = before, Epsilon = epsilon };
            var tinAfter = new TerrainGridTin { Grid = after, Epsilon = epsilon };
            if (!tinBefore.Compute() || !tinAfter.Compute())      // SurfaceError <= Epsilon (certified)
                return r;
            r.TinBefore = tinBefore.Result;
            r.TinAfter = tinAfter.Result;
            r.Volume = new TerrainVolumeDifference(r.TinBefore, r.TinAfter);
            r.Volume.Compute();                                    // CutVolume, FillVolume over the common footprint
            var breaks = new TerrainBreakLines(r.TinAfter);
            if (!breaks.Compute() || breaks.Crests.Count == 0)
                return r;
            r.Crest = breaks.Crests.OrderByDescending(c => c.Count).First();
            r.Safety = new TerrainSafetyLines(r.TinAfter, new[] { r.Crest }, safetyDistance);
            r.Safety.Compute();                                    // Lines: the points at exactly safetyDistance (horizontally)
            return r;
        }
    }
}
