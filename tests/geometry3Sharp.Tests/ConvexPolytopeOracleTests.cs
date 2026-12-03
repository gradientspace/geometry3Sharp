using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> The test oracle ConvexPolytopeOracle against analytic volumes, also where planes repeat or run through vertices. </summary>
    public class ConvexPolytopeOracleTests
    {
        static List<(Vector3d n, double b)> Box(Vector3d lo, Vector3d hi) => new List<(Vector3d n, double b)> {
            (Vector3d.AxisX, hi.x), (-Vector3d.AxisX, -lo.x), (Vector3d.AxisY, hi.y), (-Vector3d.AxisY, -lo.y), (Vector3d.AxisZ, hi.z), (-Vector3d.AxisZ, -lo.z) };

        [Fact]
        public void Cube_RepeatedPlanes_AndAPlaneThroughThreeVertices()
        {
            var cube = Box(Vector3d.Zero, Vector3d.One);
            Assert.Equal(1.0, ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(cube)), 12);
            Assert.Equal(1.0, ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(cube.Concat(cube))), 12);
            // x + y + z <= 2 runs exactly through (1,1,0), (1,0,1), (0,1,1): it cuts off the corner tetrahedron of volume 1/6
            var cut = cube.Concat(new[] { (new Vector3d(1, 1, 1).Normalized, 2 / Math.Sqrt(3)) }).ToList();
            var faces = ConvexPolytopeOracle.Faces(cut);
            Assert.Equal(5.0 / 6, ConvexPolytopeOracle.Volume(faces), 12);
            Assert.Equal(7, ConvexPolytopeOracle.Vertices(faces).Count);
            // a plane that only touches a vertex (x + y + z <= 3) changes nothing
            Assert.Equal(1.0, ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(cube.Concat(new[] { (new Vector3d(1, 1, 1).Normalized, 3 / Math.Sqrt(3)) }))), 12);
            Assert.True(ConvexPolytopeOracle.Mesh(faces).IsClosed());
        }

        [Fact]
        public void RandomPolytope_DoubledPlanes_AndBevelledCubesAtTwoPositions()
        {
            var hs = ConvexPolytopeOracle.Random(new Random(1), 8);
            double v = ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(hs));
            Assert.Equal(v, ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(hs.Concat(hs))), 12);
            // a cube offset by 0.1 with all 12 edge bevels at 0.1 from its edges (their planes run through the shifted
            // corners' neighbours): the same volume wherever the cube is
            double bevelled(Vector3d lo)
            {
                Vector3d hi = lo + Vector3d.One;
                var planes = Box(lo - 0.1 * Vector3d.One, hi + 0.1 * Vector3d.One);
                Vector3d[] ns = { Vector3d.AxisX, -Vector3d.AxisX, Vector3d.AxisY, -Vector3d.AxisY, Vector3d.AxisZ, -Vector3d.AxisZ };
                Vector3d corner(Vector3d n) => new Vector3d(n.x > 0 ? hi.x : lo.x, n.y > 0 ? hi.y : lo.y, n.z > 0 ? hi.z : lo.z);
                for (int i = 0; i < 6; ++i)
                    for (int j = i + 1; j < 6; ++j)
                        if (ns[i].Dot(ns[j]) == 0) {
                            Vector3d m = (ns[i] + ns[j]).Normalized;
                            planes.Add((m, m.Dot(corner(ns[i] + ns[j])) + 0.1));
                        }
                return ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(planes));
            }
            // each edge loses a prism of cross-section 0.5 (0.2 - 0.1 sqrt 2)^2 over its length 1, plus the corners
            double v0 = bevelled(Vector3d.Zero);
            Assert.Equal(v0, bevelled(new Vector3d(-0.5, -0.5, -0.5)), 10);
            Assert.Equal(v0, bevelled(new Vector3d(0.3, -0.7, 2.25)), 10);
            Assert.True(v0 < 1.728 && v0 > 1.728 - 12 * 1.2 * 0.5 * Math.Pow(0.2 - 0.1 * Math.Sqrt(2), 2) - 1e-9);
        }
    }
}
