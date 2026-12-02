using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2068, the defect: the certificate of Guaranteed mode ran its shortest paths on the refined terrain, slivers on steep terrain (143 s at
    /// slope 100). Public API only: this test compiles against the library before the change and fails there.
    /// </summary>
    public class TerrainSafetyCertificateMeshDefectTests
    {
        static DMesh3 Ramp(int n, double k)
        {
            var m = new DMesh3();
            var id = new int[n + 1, n + 1];
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) id[i, j] = m.AppendVertex(new Vector3d(i, j, k * i));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        // a ramp of 20 m at slope 30: on the refined terrain (263k sliver triangles) the certificate's first pass could need 3.8e7 relaxations,
        // more than a budget of 2e7, and the result was not certified; on the certificate mesh (34k triangles) it fits and certifies at 3 points
        [Fact]
        public void SteepRamp_IsCertified_WithinASmallBudget()
        {
            var crest = new List<Vector3d> { new Vector3d(5, 5, 150), new Vector3d(15, 12.5, 450) };
            var x = new TerrainSafetyLines(Ramp(20, 30), new[] { crest }, 2.5) { Mode = TerrainSafetyLines.Modes.Guaranteed, MaxCertifyRelaxations = 2e7 };
            Assert.True(x.Compute(), x.Error);
            Assert.True(x.Certified, "MaxExcess " + x.MaxExcess);
            Assert.False(x.CertifyBudgetExhausted);
            Assert.True(x.MaxExcess <= x.ExcessTolerance);
            Assert.All(x.Excess.SelectMany(e => e), e => Assert.True(e <= x.ExcessTolerance));
            Assert.Equal(0, x.UncertifiedSegments);
            Assert.True(x.MinLineDistance >= x.SafetyDistance);
        }
    }
}
