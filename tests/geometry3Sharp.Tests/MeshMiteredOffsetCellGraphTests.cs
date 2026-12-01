using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;
namespace geometry3Sharp.Tests
{
    // (#2040) the exact boolean of the mitered offset classifies with the patch-level cell graph from 2 meshes and 64 patches (ExactMeshBoolean.CellGraphMinMeshes, which is 3 by
    // default only so that binary booleans stay untouched, docs/design/EXACT_MESH_PARTITION.md 2.2). The cell graph's patch winding numbers are the per-patch rays' bit for bit,
    // so the result must be the same either way: the switches below force it off (CellGraphMinMeshes = int.MaxValue) or on (MinPatches = 1)
    public class MeshMiteredOffsetCellGraphTests
    {
        readonly ITestOutputHelper output;
        public MeshMiteredOffsetCellGraphTests(ITestOutputHelper output) { this.output = output; }

        // a small smooth non-convex solid: every Inward polyhedron overlaps its neighbours, thousands of patches, still well under a second
        static DMesh3 SmallSphere() => new Sphere3Generator_NormalizedCube { Radius = 1, EdgeVertices = 3 }.Generate().MakeDMesh();

        static DMesh3 Box() => DegenerateFamilies.Box(new Vector3d(-1, -1, -1), new Vector3d(1, 1, 1));

        static MeshMiteredOffset Run(DMesh3 m, MeshMiteredOffset.OffsetModes mode, double d, int minMeshes = 2, int minPatches = 64)
        {
            var op = new MeshMiteredOffset { Mesh = m, Mode = mode, Distance = d, ConvexInsetEnabled = false, CellGraphMinMeshes = minMeshes, CellGraphMinPatches = minPatches };
            Assert.True(op.Compute(), op.Error);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            return op;
        }

        static void AssertSame(MeshMiteredOffset a, MeshMiteredOffset b, string label)
        {
            Assert.Equal("", Invariance.Difference(a.Result, b.Result));
            Assert.Equal(a.PolyhedraCount, b.PolyhedraCount);
            Assert.Equal(a.RoundingClean, b.RoundingClean);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(a.Result, checkSelfIntersections: true));
        }

        // above the patch gate (the sphere has thousands of patches): on by default, the same result as off (Inward, Outward; DoubleSided is in the box test, it takes 4 s on the sphere); the second run is the repeat (determinism)
        [Theory]
        [InlineData(MeshMiteredOffset.OffsetModes.Inward)]
        [InlineData(MeshMiteredOffset.OffsetModes.Outward)]
        public void AboveTheGate_CellGraphIsUsedByDefault_AndTheResultIsTheSameAsWithoutIt(MeshMiteredOffset.OffsetModes mode)
        {
            DMesh3 sphere = SmallSphere();
            var on = Run(sphere, mode, 0.1);
            Assert.True(on.UsedCellGraph);
            Assert.True(on.BooleanPatches >= 64);
            var off = Run(sphere, mode, 0.1, minMeshes: int.MaxValue);
            Assert.False(off.UsedCellGraph);
            AssertSame(on, off, mode.ToString());
            var again = Run(sphere, mode, 0.1);
            Assert.Equal("", Invariance.Difference(on.Result, again.Result));
        }

        // even a box has hundreds of patches in the offset's arrangement (the prisms and wedges overlap), so the gate of 64 is passed by every solid: the cell graph is on by default,
        // and the same result as off in every mode; with a mesh minimum above the offset's two meshes it stays off
        [Theory]
        [InlineData(MeshMiteredOffset.OffsetModes.Inward)]
        [InlineData(MeshMiteredOffset.OffsetModes.Outward)]
        [InlineData(MeshMiteredOffset.OffsetModes.DoubleSided)]
        public void ABox_UsesTheCellGraphByDefault_AndTheResultIsTheSameAsWithoutIt(MeshMiteredOffset.OffsetModes mode)
        {
            DMesh3 box = Box();
            var byDefault = Run(box, mode, 0.1);
            Assert.True(byDefault.UsedCellGraph, "patches " + byDefault.BooleanPatches);
            var off = Run(box, mode, 0.1, minMeshes: int.MaxValue);
            Assert.False(off.UsedCellGraph);
            AssertSame(byDefault, off, mode.ToString());
            Assert.False(Run(box, mode, 0.1, minMeshes: 3).UsedCellGraph);
        }

        // the gate is the patch count: at its own number the cell graph is used, one above it is not
        [Fact]
        public void TheGateIsThePatchCount()
        {
            DMesh3 sphere = SmallSphere();
            int patches = Run(sphere, MeshMiteredOffset.OffsetModes.Inward, 0.1).BooleanPatches;
            Assert.True(Run(sphere, MeshMiteredOffset.OffsetModes.Inward, 0.1, minPatches: patches).UsedCellGraph);
            Assert.False(Run(sphere, MeshMiteredOffset.OffsetModes.Inward, 0.1, minPatches: patches + 1).UsedCellGraph);
        }

        // frames: in every similarity the cell graph's result is the per-patch result of the same frame bit for bit (the cell graph is not used in a frame where the arrangement culls
        // triangles: there the two runs are the same code), and the 2^k frames scale the reference bit for bit
        [Fact]
        public void Similarities_EveryFrameGivesTheSamePerPatchResult_Pow2FramesScaleBitForBit()
        {
            DMesh3 sphere = Box();
            double d = 0.1;
            var reference = Run(sphere, MeshMiteredOffset.OffsetModes.Inward, d);
            Assert.True(reference.UsedCellGraph);
            int used = 0, frames = 0;
            foreach (Similarity s in Similarity.All())
            {
                DMesh3 input = Invariance.Transformed(sphere, s);
                var on = Run(input, MeshMiteredOffset.OffsetModes.Inward, s.ApplyLength(d));
                var off = Run(input, MeshMiteredOffset.OffsetModes.Inward, s.ApplyLength(d), minMeshes: int.MaxValue);
                AssertSame(on, off, s.Name);
                ++frames;
                if (on.UsedCellGraph) ++used;
                if (s.IsExact && s.Scale != 1 && s.IsRotated == false && s.Translation == Vector3d.Zero)
                {
                    Assert.True(on.UsedCellGraph, s.Name);
                    Assert.Equal("", Invariance.Difference(reference.Result, Invariance.MappedBack(on.Result, s)));
                }
            }
            output.WriteLine($"{used} of {frames} frames used the cell graph");
            Assert.True(used > 0);
        }

        // reuse: one instance computed twice, then with the cell graph off and on again
        [Fact]
        public void Reuse_ComputeTwice_FollowsTheSwitches()
        {
            var op = new MeshMiteredOffset { Mesh = SmallSphere(), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.1, ConvexInsetEnabled = false };
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.UsedCellGraph);
            DMesh3 first = new DMesh3(op.Result);
            Assert.True(op.Compute(), op.Error);
            Assert.Equal("", Invariance.Difference(first, op.Result));
            op.CellGraphMinMeshes = int.MaxValue;
            Assert.True(op.Compute(), op.Error);
            Assert.False(op.UsedCellGraph);
            Assert.Equal("", Invariance.Difference(first, op.Result));
            op.CellGraphMinMeshes = 2;
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.UsedCellGraph);
            Assert.Equal("", Invariance.Difference(first, op.Result));
        }
    }
}
