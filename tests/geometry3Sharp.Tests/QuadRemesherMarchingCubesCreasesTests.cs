using System.Collections.Generic;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1798: PreserveCreases on a closed, smooth marching-cubes surface (the union of two spheres) dropped a face at the default
    /// CreaseAngleDegrees = 30: its slivers (area about 2e-15) read as creases. With #1797 a closed input gives a closed result or a non-Success
    /// status in every frame of Similarity.All(). In "rotated, scale 1e-3, utm" 14 slivers round to exactly zero area: the cross field gives
    /// their vertices a field from their neighbours (#1799, it refused the whole mesh before).
    /// </summary>
    public class QuadRemesherMarchingCubesCreasesTests
    {
        static readonly object gate = new object();
        static DMesh3 surface;

        static DMesh3 Surface()
        {
            lock (gate) {
                if (surface == null) {
                    var u = new ImplicitNaryUnion3d { Children = new List<BoundedImplicitFunction3d> {
                        new ImplicitSphere3d { Origin = Vector3d.Zero, Radius = 0.6 },
                        new ImplicitSphere3d { Origin = new Vector3d(0.7, 0.2, 0.1), Radius = 0.5 } } };
                    var mc = new MarchingCubes { Implicit = u, Bounds = u.Bounds().Expanded(0.1), CubeSize = 0.05, ParallelCompute = false };
                    mc.Generate();
                    surface = mc.Mesh;
                }
                return new DMesh3(surface);
            }
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        [Theory, MemberData(nameof(Frames))]
        public void PreserveCreases_OnAMarchingCubesSurface_GivesAClosedResultOrANonSuccessStatus(string frame)
        {
            Similarity sim = Similarity.ByName(frame);
            DMesh3 m = Surface();
            Assert.True(m.IsClosed());
            var qr = new QuadRemesher(Invariance.Transformed(m, sim)) { TargetEdgeLength = sim.Scale * 0.1, PreserveCreases = true };
            qr.Compute();
            Assert.True(qr.Status == QuadRemeshStatus.Success, frame + ": " + qr.Status + " " + qr.Error);
            PolyMeshMetrics pm = PolyMeshMetrics.Compute(qr.Result);
            Assert.True(pm.IsManifold, frame + ": not manifold");
            Assert.Equal(0, pm.BoundaryVertices);
            Assert.Equal(2, pm.EulerCharacteristic);
            Assert.Equal(0, qr.DroppedFaces);
            for (int v = 0; v < qr.Result.VertexCount; ++v) Assert.True(qr.Result.GetVertex(v).IsFinite);
            Assert.True(pm.QuadFraction >= 0.75, frame + ": quads " + pm.QuadFraction);
        }
    }
}
