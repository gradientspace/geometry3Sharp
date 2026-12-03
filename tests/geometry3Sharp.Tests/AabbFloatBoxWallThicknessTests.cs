using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// MeshWallThickness runs its ray and inscribed sphere queries through DMeshAABBTree3's float boxes. Removing the
    /// allocation of their conversion must not change a value: the hashes of the bits of the thicknesses were
    /// captured on master (de27acb0f) before the change.
    /// They show that whole results are unchanged, not that the boxes are right: the box padding (box_eps) hides a
    /// 1 ulp change of a float box. AabbFloatBoxConversionTests pins the conversion bit for bit.
    /// </summary>
    public class AabbFloatBoxWallThicknessTests
    {
        static long Hash(double[] a)
        {
            long h = 1469598103934665603L;
            foreach (double d in a) h = (h ^ BitConverter.DoubleToInt64Bits(d)) * 1099511628211L;
            return h;
        }

        static DMesh3 Ball(double r, int ev, Vector3d c)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = r, EdgeVertices = ev }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, c);
            return m;
        }

        [Theory]
        [InlineData("ball", MeshWallThickness.Methods.Ray, 8226361526986142141L, -2172566634898287569L)]
        [InlineData("ball", MeshWallThickness.Methods.InscribedSphere, 5242517821820672126L, 2316458370016775326L)]
        [InlineData("slab", MeshWallThickness.Methods.Ray, 3618955474339045745L, -8442333840870196037L)]
        [InlineData("slab", MeshWallThickness.Methods.InscribedSphere, 1089291909249682422L, 4540719142137217727L)]
        [InlineData("utm", MeshWallThickness.Methods.Ray, -8657043621785081128L, -6190624186114228469L)]
        [InlineData("utm", MeshWallThickness.Methods.InscribedSphere, 4219822554023826897L, 3394173155689200977L)]
        public void Thickness_BitIdenticalToMaster(string name, MeshWallThickness.Methods method, long vertexHash, long triangleHash)
        {
            DMesh3 m = name == "ball" ? Ball(2, 8, Vector3d.Zero)
                : name == "slab" ? new GridBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(3, 2, 0.25)), EdgeVertices = 6 }.Generate().MakeDMesh()
                : Ball(2, 8, new Vector3d(500000.25, 5642000.5, 340));
            var w = new MeshWallThickness(m) { Method = method };
            Assert.True(w.Compute());
            Assert.Equal(vertexHash, Hash(w.VertexThickness));
            Assert.Equal(triangleHash, Hash(w.TriangleThickness));
        }
    }
}
