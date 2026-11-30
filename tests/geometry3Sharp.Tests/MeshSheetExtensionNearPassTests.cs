using System;
using System.Linq;
using g3;
using gs;
using geometry3Sharp.Tests.SheetExt;
using Xunit;
using Status = gs.MeshSheetExtension.ExtensionStatus;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1704: the gap behind a rim ray's exit (which sizes the overshoot of the new point) counts an edge of the workpiece that the ray passes
    /// within the operation's tolerance tolOn as reached. Before, a ray that passed an edge 1e-16 outside reached the next surface much later
    /// than the same ray 1e-16 inside or exactly on the edge, so its new point landed elsewhere and the outcome depended on the frame's rounding
    /// (with the accurate shallow-ray t of #1705: the rotated "thick pin touching the outer edge" refused with OuterEdgeInside).
    /// </summary>
    public class MeshSheetExtensionNearPassTests
    {
        // the slot case (block [0, 9.5] x [0, 10] x [0, 10], slot to x 9.55, fin to 9.85) with a pin at x 9.51 .. 9.54, z 1 .. 8, from y = y0 to the end of the slot (y 10);
        // the sheet z = 5 ends at x = 9.4 with a rim vertex at y = 4.5, whose ray (+x) exits the slot wall at depth 0.1 and passes the pin's front
        // edge (x 9.51, y y0) at depth 0.11: on it for y0 = 4.5, 1e-16 beside it for y0 = 4.5 +- an ulp
        static MeshSheetExtension Run(double y0, int pinKind = 0)
        {
            DMesh3 slotFin = SheetGeometry.PrismXZ(new[] {
                new Vector2d(0, 0), new Vector2d(9.85, 0), new Vector2d(9.85, 10), new Vector2d(9.55, 10),
                new Vector2d(9.55, 2), new Vector2d(9.5, 2), new Vector2d(9.5, 10), new Vector2d(0, 10) }, 0, 10);
            // pinKind 1, a wedge along y: the cross-section (9.51, 5), (9.54, 1.5), (9.54, 8) in x and z, standing in the base: its front is the edge
            // x 9.51, z 5, and the ray passes that edge's end point (9.51, y0, 5), a vertex. pinKind 2, a wedge along x (x 9.51 .. 9.54): the
            // cross-section (y0, 5), (10, 1.5), (10, 8) in y and z: its apex edge (y0, 5) runs parallel to the ray, 1e-16 beside it or on it
            DMesh3 pin;
            if (pinKind == 1)
                pin = SheetGeometry.PrismXZ(new[] { new Vector2d(9.51, 5), new Vector2d(9.54, 1.5), new Vector2d(9.54, 8) }, y0, 10.0);
            else if (pinKind == 2) {
                pin = SheetGeometry.Transformed(SheetGeometry.PrismXZ(new[] { new Vector2d(y0, 5), new Vector2d(10, 1.5), new Vector2d(10, 8) }, 9.51, 9.54),
                    q => new Vector3d(q.y, q.x, q.z));
                pin.ReverseOrientation();      // (the swap of x and y is a reflection)
            } else
                pin = SheetGeometry.Box(9.51, y0, 1.0, 9.54, 10.0, 8.0);
            DMesh3 w = SheetGeometry.Union(slotFin, pin);
            DMesh3 sheet = SheetGeometry.Grid(new[] { -2.3, 1.1, 5.0, 9.4 }, new[] { 0.3, 2.0, 4.0, 4.5, 6.0, 8.0, 9.7 }, (x, y) => 5, false);
            var op = new MeshSheetExtension { Sheet = sheet, Workpiece = w };
            op.Compute();
            return op;
        }

        static Vector3d NewPointAt45(MeshSheetExtension op)
        {
            Assert.True(op.Status == Status.Success, op.Status + ": " + op.Report.Witness);
            return op.Result.Vertices().Where(v => v.y == 4.5 && v.z == 5).OrderBy(v => v.x).Last();
        }

        [Fact]
        public void ExitBesideAConvexEdgeOfTheExitFace_IsNoNearPass()
        {
            // review of #1704: cube [0, 10]^3, a sheet z = 5 whose middle rim vertex R has the ray u = (sin 0.12, cos 0.12, 0): it leaves the face
            // x = 10 at 0.12 rad, h = k tolOn short of the cube's edge (10, 10, z), which it then passes within h sin 0.12. That edge bounds the
            // exit face: no surface the ray reaches, so the gap stays the convex box's (none) and the new point is the one for h = 0
            double a = 0.12, tolOn = 64 * Math.Pow(2, -52) * 10;
            Vector3d u = new Vector3d(Math.Sin(a), Math.Cos(a), 0), v = new Vector3d(Math.Cos(a), -Math.Sin(a), 0);
            Vector3d first = Vector3d.Zero;
            for (int k = 0; k <= 12; ++k) {
                double h = k * tolOn;
                Vector3d R = new Vector3d(10 - 0.5 * u.x, 10 - h - 0.5 * u.y, 5);
                DMesh3 grid = SheetGeometry.Grid(new[] { -5.0, -2.0, 0.0 }, new[] { -0.5, 0.0, 0.05 }, (x, y) => 5, false);
                DMesh3 sheet = SheetGeometry.Transformed(grid, q => R + q.x * u + q.y * v);
                sheet.ReverseOrientation();      // (u, v is a reflection of x, y)
                var op = new MeshSheetExtension { Sheet = sheet, Workpiece = SheetGeometry.Box(0, 0, 0, 10, 10, 10), MaxExtension = 10 };
                op.Compute();
                Assert.True(op.Status == Status.Success, "h = " + k + " tolOn: " + op.Status + " " + op.Report.Witness);
                Vector3d p = op.Result.Vertices().Where(w => (w - R).Length > 1e-9 && Math.Abs((w - R).Dot(v)) < 1e-9).OrderBy(w => (w - R).Dot(u)).Last();
                if (k == 0) first = p - R;
                else Assert.True(((p - R) - first).Length < 1e-9, "h = " + k + " tolOn: " + (p - R) + " against " + first);
            }
        }

        [Fact]
        public void RayPassingAVertexWhoseEdgesAllPointAway_CountsByTheEndPoint()
        {
            // a wedge above the strip's plane (a prism along y from y0 to 10, cross-section (9.52, 5 + tolOn / 2), (9.56, 6), (9.56, 8), joined to the fin): the ray
            // of the rim vertex at y = 4.5 passes under its lowest edge's interior for y0 = 4.25, and for y0 = 4.5 + tolOn / 4 only its end
            // point, within 0.56 tolOn, while every edge at that vertex has its closest point to the ray's line clearly outside it (only the
            // end-point check finds it). Both give the gap to x 9.52, so the same new point
            double tolOn = 64 * Math.Pow(2, -52) * 10;
            Func<double, MeshSheetExtension> run = y0 => {
                DMesh3 slotFin = SheetGeometry.PrismXZ(new[] {
                    new Vector2d(0, 0), new Vector2d(9.85, 0), new Vector2d(9.85, 10), new Vector2d(9.55, 10),
                    new Vector2d(9.55, 2), new Vector2d(9.5, 2), new Vector2d(9.5, 10), new Vector2d(0, 10) }, 0, 10);
                DMesh3 wedge = SheetGeometry.PrismXZ(new[] { new Vector2d(9.52, 5 + tolOn / 2), new Vector2d(9.56, 6), new Vector2d(9.56, 8) }, y0, 10.0);
                DMesh3 w = SheetGeometry.Union(slotFin, wedge);
                DMesh3 sheet = SheetGeometry.Grid(new[] { -2.3, 1.1, 5.0, 9.4 }, new[] { 0.3, 2.0, 4.0, 4.5, 6.0, 8.0, 9.7 }, (x, y) => 5, false);
                var op = new MeshSheetExtension { Sheet = sheet, Workpiece = w };
                op.Compute();
                return op;
            };
            var ops = new[] { run(4.25), run(4.5 + tolOn / 4) };
            Assert.True(ops.All(o => o.Status == Status.Success), string.Join("; ", ops.Select(o => o.Status + " " + o.Report.Witness)));
            Vector3d a = NewPointAt45(ops[0]), b = NewPointAt45(ops[1]);
            Assert.True(a.x > 9.5 && a.x < 9.52, a.ToString());
            Assert.Equal(a, b);
        }

        // a cube [0, 10]^3 and a sheet through the rim vertex R whose ray is u, with the rim edge along v (both unit, v perpendicular to u), the
        // sheet R + s u + t v for s in [-5, 0], t in [-0.5, 0.05]
        static MeshSheetExtension CubeRun(Vector3d R, Vector3d u, Vector3d v)
        {
            DMesh3 grid = SheetGeometry.Grid(new[] { -5.0, -2.0, 0.0 }, new[] { -0.5, 0.0, 0.05 }, (x, y) => 0, false);
            Vector3d w = u.Cross(v);
            DMesh3 sheet = SheetGeometry.Transformed(grid, q => R + q.x * u + q.y * v + q.z * w);
            if (w.z < 0) sheet.ReverseOrientation();
            var op = new MeshSheetExtension { Sheet = sheet, Workpiece = SheetGeometry.Box(0, 0, 0, 10, 10, 10), MaxExtension = 10 };
            op.Compute();
            return op;
        }

        static Vector3d NewPointOf(MeshSheetExtension op, Vector3d R, Vector3d u, Vector3d v)
        {
            return op.Result.Vertices().Where(w => (w - R).Length > 1e-9 && Math.Abs((w - R).Dot(v)) < 1e-9).OrderBy(w => (w - R).Dot(u)).Last() - R;
        }

        [Fact]
        public void ExitWithinFourTolOfACornerEdgeOutOfTheExitPlane_IsNoNearPass()
        {
            // the ray leaves the face x = 10 h short of the cube's corner (10, 10, 10) in y and in z, at 0.3 rad to the face: the corner's edge
            // along -x leaves the exit plane, and its closest approach to the ray is at the exit point itself, within 4 tolOn of it: no
            // surface ahead (the 4 tolOn exclusion around the exit point), so the new point is the one for an exit well clear of the corner
            double tolOn = 64 * Math.Pow(2, -52) * 10;
            Vector3d u = new Vector3d(Math.Sin(0.3), Math.Cos(0.3) * Math.Sqrt(0.5), Math.Cos(0.3) * Math.Sqrt(0.5));
            Vector3d v = new Vector3d(0, Math.Sqrt(0.5), -Math.Sqrt(0.5));
            Vector3d first = Vector3d.Zero;
            foreach (double k in new[] { 1e6, 0.5, 1, 1.5, 2, 2.5 }) {
                double h = k * tolOn;
                Vector3d R = new Vector3d(10, 10 - h, 10 - h) - u * 0.5;
                var op = CubeRun(R, u, v);
                Assert.True(op.Status == Status.Success, "h = " + k + " tolOn: " + op.Status + " " + op.Report.Witness);
                Vector3d p = NewPointOf(op, R, u, v);
                if (k == 1e6) first = p;
                else Assert.True((p - first).Length < 1e-9, "h = " + k + " tolOn: " + p + " against " + first);
            }
        }

        [Fact]
        public void WedgeWeldedToTheExitFace_ItsEdgeOutOfThePlaneCounts()
        {
            // review of #1981: an obstacle welded to the exit face (a wedge along x from the slot wall x = 9.5 to 9.54, its apex edge (y0, 5)
            // parallel to the ray): edges that start at a vertex of the exit face but leave its plane count for the gap, so the ray on the apex,
            // an ulp beside it and half the tolerance beside it get the same new point
            Func<double, MeshSheetExtension> run = y0 => {
                DMesh3 slotFin = SheetGeometry.PrismXZ(new[] {
                    new Vector2d(0, 0), new Vector2d(9.85, 0), new Vector2d(9.85, 10), new Vector2d(9.55, 10),
                    new Vector2d(9.55, 2), new Vector2d(9.5, 2), new Vector2d(9.5, 10), new Vector2d(0, 10) }, 0, 10);
                DMesh3 pin = SheetGeometry.Transformed(SheetGeometry.PrismXZ(new[] { new Vector2d(y0, 5), new Vector2d(10, 1.5), new Vector2d(10, 8) }, 9.4, 9.54),
                    q => new Vector3d(q.y, q.x, q.z));
                pin.ReverseOrientation();
                DMesh3 w = SheetGeometry.Union(slotFin, pin);
                DMesh3 sheet = SheetGeometry.Grid(new[] { -2.3, 1.1, 5.0, 9.4 }, new[] { 0.3, 2.0, 4.0, 4.5, 6.0, 8.0, 9.7 }, (x, y) => 5, false);
                var op = new MeshSheetExtension { Sheet = sheet, Workpiece = w };
                op.Compute();
                return op;
            };
            double ulp = 8.881784197001252e-16, half = 32 * Math.Pow(2, -52) * 10;
            var ops = new[] { run(4.5), run(4.5 + ulp), run(4.5 + half) };
            Assert.True(ops.All(o => o.Status == ops[0].Status), string.Join("; ", ops.Select(o => o.Status + " " + o.Report.Witness)));
            if (ops[0].Status == Status.Success) {
                Vector3d a = NewPointAt45(ops[0]);
                Assert.Equal(a, NewPointAt45(ops[1]));
                Assert.Equal(a, NewPointAt45(ops[2]));
            }
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void ThickPinTouchingTheOuterEdge_SucceedsInEveryFrame(string name)
        {
            // the rotated frame refused (OuterEdgeInside after 14 subdivisions) with #1705's accurate t: a subdivision ray in the plane of the
            // pin's side wall passed the pin's front edge 1e-16 outside, so its new point landed beside the pin; now it succeeds in every frame
            // with the identity frame's volume (mapped back)
            Similarity sim = Similarity.ByName(name);
            SheetRun b = SheetRunner.Run(MeshSheetExtensionTests.Get("thick pin touching the outer edge (routed round)"));
            SheetRun r = SheetRunner.Run(MeshSheetExtensionTests.Get("thick pin touching the outer edge (routed round)"), p => sim.Apply(p));
            Assert.True(r.Status == Status.Success, name + ": " + r.Status + " " + r.Report.Witness);
            Assert.Equal("", r.NotClean);
            double s3 = sim.Scale * sim.Scale * sim.Scale;
            Assert.True(Math.Abs(r.Kept / s3 - b.Kept) <= 1e-5 * Math.Abs(SheetRunner.Volume(r.W)) / s3, name + ": kept " + r.Kept / s3 + " against " + b.Kept);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void RayPassingAnEdgeOrVertexWithinRounding_OnInsideOrOutside_GetsTheSameNewPoint(int pinKind)
        {
            // (and half the tolerance outside, beyond any rounding: there only the end-point check finds the wedge's vertex, whose edges all
            // have their closest point to the ray's line clearly outside them; tolOn = 64 * 2^-52 * 10, the largest coordinate)
            double ulp = 8.881784197001252e-16, half = 32 * Math.Pow(2, -52) * 10;      // of 4.5
            var ops = new[] { Run(4.5, pinKind), Run(4.5 + ulp, pinKind), Run(4.5 - ulp, pinKind), Run(4.5 + half, pinKind) };
            Assert.True(ops.All(o => o.Status == Status.Success), string.Join("; ", ops.Select(o => o.Status + " " + o.Report.Witness)));
            Vector3d on = NewPointAt45(ops[0]), outside = NewPointAt45(ops[1]), inside = NewPointAt45(ops[2]), halfOut = NewPointAt45(ops[3]);
            Assert.Equal(on, halfOut);
            Assert.True(on.x > 9.5 && on.x < 9.51, on.ToString());      // short of the pin's front face (the gap to it is 0.01)
            Assert.Equal(on, outside);
            Assert.Equal(on, inside);
        }
    }
}
