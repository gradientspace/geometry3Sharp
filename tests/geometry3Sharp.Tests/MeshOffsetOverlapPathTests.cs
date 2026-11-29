using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1832: the input check of MeshOffset against the path without it, in one process (MeshOffset.SkipOverlapCheckForTests).
    /// Its own file, apart from MeshOffsetOverlapTests: those use the public API only, so that they compile against the base
    /// library (new-tests-on-base); these use the internal switch.
    /// </summary>
    public class MeshOffsetOverlapPathTests
    {
        static DMesh3 Box(Vector3d c, double h) =>
            new TrivialBox3Generator() { Box = new Box3d(c, Vector3d.One * h) }.Generate().MakeDMesh();

        static DMesh3 Overlapping()
        {
            DMesh3 m = Box(Vector3d.Zero, 0.5);
            new MeshEditor(m).AppendMesh(Box(new Vector3d(0.5, 0.3, 0.2), 0.5));
            return m;
        }

        static DMesh3 AcceptedInput(string name)
        {
            DMesh3 m = Box(Vector3d.Zero, 2), inner = Box(Vector3d.Zero, 1);    // "hollow": the inner shell reversed
            inner.ReverseOrientation();
            new MeshEditor(m).AppendMesh(inner);
            return m;
        }

        static MeshOffset Run(DMesh3 m, double d)
        {
            var o = new MeshOffset(m, d);
            o.Compute();
            return o;
        }

        // a clean input is offset as before, bit for bit: compared in this process with the path without the check (an internal,
        // thread-static switch), not with recorded hashes (the input's cos and sin, and so the result's bits, differ by platform).
        // One component (no arrangement) and a hollow box (the arrangement runs and accepts it)
        [Theory]
        [InlineData("cylinder", -1.5)]
        [InlineData("cylinder", 1.5)]
        [InlineData("hollow", 0.4)]
        public void CleanInput_BitIdenticalToThePathWithoutTheCheck(string name, double d)
        {
            DMesh3 m = name == "hollow" ? AcceptedInput("hollow") : Cylinder();
            MeshOffset with = Run(m, d), without;
            try {
                MeshOffset.SkipOverlapCheckForTests = true;
                without = Run(m, d);
            } finally {
                MeshOffset.SkipOverlapCheckForTests = false;
            }
            Assert.Equal(MeshOffset.Status.Success, with.ResultStatus);
            Assert.Equal("", Invariance.Difference(without.Result, with.Result));
        }

        // and the switch is the check: without it the #1832 repro is offset (the cavity of before)
        [Fact]
        public void WithoutTheCheck_TheRepro_IsOffset()
        {
            try {
                MeshOffset.SkipOverlapCheckForTests = true;
                Assert.Equal(MeshOffset.Status.Success, Run(Overlapping(), 0.1).ResultStatus);
            } finally {
                MeshOffset.SkipOverlapCheckForTests = false;
            }
        }

        static DMesh3 Cylinder()
        {
            const int slices = 24;
            var m = new DMesh3();
            int bc = m.AppendVertex(Vector3d.Zero), tc = m.AppendVertex(new Vector3d(0, 0, 17));
            var lo = new int[slices];
            var hi = new int[slices];
            for (int i = 0; i < slices; ++i) {
                double a = 2 * Math.PI * i / slices;
                lo[i] = m.AppendVertex(new Vector3d(6 * Math.Cos(a), 6 * Math.Sin(a), 0));
                hi[i] = m.AppendVertex(new Vector3d(6 * Math.Cos(a), 6 * Math.Sin(a), 17));
            }
            for (int i = 0; i < slices; ++i) {
                int j = (i + 1) % slices;
                m.AppendTriangle(bc, lo[j], lo[i]);
                m.AppendTriangle(tc, hi[i], hi[j]);
                m.AppendTriangle(lo[i], lo[j], hi[j]);
                m.AppendTriangle(lo[i], hi[j], hi[i]);
            }
            return m;
        }

    }
}
