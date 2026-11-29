using System;
using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// Feature-preserving mitered solid offset/inset and open CAD sheet thickening with MeshMiteredOffset,
    /// plus SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet.
    /// </summary>
    public static class MiteredOffsetExample
    {
        /// <summary>
        /// Outward mitered offset of a unit cube [0,1]^3 by d = 0.2: keeps all 6 planar faces planar
        /// and extends corners to the exact intersection of the shifted planes ([-0.2, 1.2]^3, volume 1.4^3).
        /// </summary>
        public static MeshMiteredOffset OutwardCubeOffset(double distance = 0.2)
        {
            DMesh3 cube = new TrivialBox3Generator() {
                Box = new Box3d(new AxisAlignedBox3d(Vector3d.Zero, Vector3d.One))
            }.Generate().MakeDMesh();
            var op = new MeshMiteredOffset {
                Mesh = cube,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = distance,
                MiterLimit = 4.0
            };
            op.Compute();
            return op;
        }

        /// <summary>
        /// Double-sided thickening of an open 90-degree CAD L-bracket sheet by +/-0.05 (total wall thickness 0.1)
        /// into a closed manifold solid with a crisp outer corner and flat boundary rim caps.
        /// </summary>
        public static MeshMiteredOffset ThickenOpenBracket(double halfThickness = 0.05)
        {
            DMesh3 sheet = BuildOpenLBracket();
            var op = new MeshMiteredOffset {
                Mesh = sheet,
                Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                Distance = halfThickness,
                MiterLimit = 4.0
            };
            op.Compute();
            return op;
        }

        /// <summary>
        /// Union of a closed base block with an open CAD L-bracket via SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet.
        /// </summary>
        public static SolidBooleanPipeline UnionWithThickenedSheet(double halfThickness = 0.05)
        {
            DMesh3 baseBlock = new TrivialBox3Generator() {
                Box = new Box3d(new AxisAlignedBox3d(new Vector3d(-0.5, -0.5, -1.0), new Vector3d(1.5, 1.5, 0.0)))
            }.Generate().MakeDMesh();
            DMesh3 bracket = BuildOpenLBracket();
            var pipeline = new SolidBooleanPipeline(baseBlock, bracket, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = halfThickness
            };
            pipeline.Compute();
            return pipeline;
        }

        static DMesh3 BuildOpenLBracket()
        {
            var m = new DMesh3();
            int a0 = m.AppendVertex(new Vector3d(0, 0, 0));
            int a1 = m.AppendVertex(new Vector3d(2, 0, 0));
            int a2 = m.AppendVertex(new Vector3d(2, 1, 0));
            int a3 = m.AppendVertex(new Vector3d(0, 1, 0));
            int b1 = m.AppendVertex(new Vector3d(0, 0, 2));
            int b2 = m.AppendVertex(new Vector3d(0, 1, 2));
            m.AppendTriangle(a0, a1, a2);
            m.AppendTriangle(a0, a2, a3);
            m.AppendTriangle(a0, a3, b2);
            m.AppendTriangle(a0, b2, b1);
            return m;
        }
    }
}
