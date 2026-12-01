using System;
using System.Collections.Generic;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786: the spacing estimate of PointCloudNormals is shared with ClothSimulationFilter (UniquePoints, UnitFrame,
    /// SpacingFromNeighbourDistances). Its value is pinned to the bits it had before the extraction, on a cloud with exact
    /// duplicates at UTM coordinates.
    /// </summary>
    public class PointCloudNormalsSpacingPinTests
    {
        // a cylinder of radius 3 (0.75 apart around it, 0.25 along it), jittered, at UTM coordinates; every 7th point twice
        static List<Vector3d> Cloud()
        {
            var rnd = new Random(11);
            var pts = new List<Vector3d>();
            for (int j = 0; j < 25; ++j)
                for (int i = 0; i < 25; ++i) {
                    double u = i * 0.25 + 0.05 * (rnd.NextDouble() - 0.5), v = j * 0.25 + 0.05 * (rnd.NextDouble() - 0.5);
                    var p = new Vector3d(632117.25 + 3 * Math.Cos(u), 5712043.5 + 3 * Math.Sin(u), 113.75 + v);
                    pts.Add(p);
                    if ((i + j) % 7 == 0) pts.Add(p);
                }
            return pts;
        }

        [Fact]
        public void Spacing_IsTheSameBitsAsBeforeTheExtraction()
        {
            var pn = new PointCloudNormals(Cloud());
            Assert.True(pn.Compute());
            Assert.Equal(0x3FE0F8D07A36F616L, BitConverter.DoubleToInt64Bits(pn.Spacing));
        }
    }
}
