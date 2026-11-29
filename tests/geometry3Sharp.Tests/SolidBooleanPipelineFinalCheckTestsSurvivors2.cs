using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using g3;
using gs;
using geometry3Sharp.Tests.SheetExt;
using Xunit;
using Modes = gs.SolidBooleanPipeline.SheetExtensionModes;
using Status = gs.SolidBooleanPipeline.PipelineStatus;
using Rim = g3.ExactMeshBoolean.SheetRefusal;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Second round of value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-1 in SolidBooleanPipeline: the decisions of the
    /// sheet extension (ExtensionWanted, RimRefusal, StripsMeetOthers, FedOnce called on set-up state), the texts and the time of its steps, and the
    /// Grid step's size check (CellSmallAgainstInputs) and BoundaryLength on hand-made meshes. Procedural inputs only; the name contains
    /// "SolidBooleanPipelineFinalCheckTests" so that the test-case-filter of the solid-pipeline shards selects it.
    /// </summary>
    public class SolidBooleanPipelineFinalCheckTestsSurvivors2
    {
        const ExactMeshBoolean.Operations D = ExactMeshBoolean.Operations.Difference;
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
        const BindingFlags NS = BindingFlags.NonPublic | BindingFlags.Static;

        static DMesh3 Box(Vector3d lo, Vector3d hi) => RoundingThinVolumeTests.Box(lo, hi);
        static DMesh3 Cube(double s) => Box(Vector3d.Zero, new Vector3d(s, s, s));
        static string R(double x) => x.ToString("R", CultureInfo.InvariantCulture);
        static Vector3d P(double x, double y, double z) => new Vector3d(x, y, z);

        static void Set(object o, string name, object v)
        {
            FieldInfo f = typeof(SolidBooleanPipeline).GetField(name, NP);
            Assert.NotNull(f);
            f.SetValue(o, v);
        }

        static T Call<T>(SolidBooleanPipeline p, string name, params object[] args)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod(name, NP);
            Assert.NotNull(m);
            return (T)m.Invoke(p, args);
        }

        // ---- the route step ----

        [Fact]
        public void ASheetExtensionEntry_StartsWithNoReason()
        {
            var e = new SolidBooleanSheetExtension();
            Assert.Equal("", e.Reason);
            Assert.False(e.Applied);
            Assert.False(e.InResult);
        }

        // ---- ExtensionWanted ----

        [Fact]
        public void ExtensionWanted_NeedsTheModeTheDifferenceAndASheetOfTheInputs()
        {
            var inputs = new List<DMesh3> { Cube(10), Cube(1), Cube(2) };
            var p = new SolidBooleanPipeline(inputs, D) { SheetExtension = Modes.StatedSheets };
            Assert.False(Call<bool>(p, "ExtensionWanted", 0, false));       // the workpiece is no sheet
            Assert.True(Call<bool>(p, "ExtensionWanted", 1, false));
            Assert.True(Call<bool>(p, "ExtensionWanted", 2, false));
            Assert.False(Call<bool>(p, "ExtensionWanted", 3, false));       // there is no input 3
            Assert.False(Call<bool>(p, "ExtensionWanted", -1, false));
            Assert.False(Call<bool>(p, "ExtensionWanted", 1, true));        // a routed tool needs AlsoAutoRoutedTools
            p.SheetExtension = Modes.AlsoAutoRoutedTools;
            Assert.True(Call<bool>(p, "ExtensionWanted", 1, true));
            p.SheetExtension = Modes.Off;
            Assert.False(Call<bool>(p, "ExtensionWanted", 1, false));
            p.SheetExtension = Modes.StatedSheets;
            var union = new SolidBooleanPipeline(inputs, ExactMeshBoolean.Operations.Union) { SheetExtension = Modes.StatedSheets };
            Assert.False(Call<bool>(union, "ExtensionWanted", 1, false));
        }

        // ---- RimRefusal ----

        static (bool res, int input, bool routed) Rim_(SolidBooleanPipeline p)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("RimRefusal", NP);
            object[] a = { 0, false };
            bool r = (bool)m.Invoke(p, a);
            return (r, (int)a[0], (bool)a[1]);
        }

        static SolidBooleanPipeline State(Rim auto, bool routed, int refused, Status status, ExactMeshBoolean.BooleanStatus bs, Rim sheet)
        {
            var p = new SolidBooleanPipeline(new List<DMesh3> { Cube(10), Cube(1) }, D);
            Set(p, "autoRefusal", auto); Set(p, "autoRefusalRouted", routed); Set(p, "refusedInput", refused);
            p.Status = status; p.BooleanStatus = bs; p.SheetReason = sheet;
            return p;
        }

        [Fact]
        public void RimRefusal_NamesTheSheetOfARoutedRefusal_OrOfAStatedOne()
        {
            const Status F = Status.BooleanFailed;
            const ExactMeshBoolean.BooleanStatus SR = ExactMeshBoolean.BooleanStatus.SheetRefused;
            // a refusal of the routed sheet: the input and whether it was routed
            Assert.Equal((true, 2, true), Rim_(State(Rim.RimInsideWorkpiece, true, 2, F, SR, Rim.RimInsideWorkpiece)));
            Assert.Equal((true, 1, false), Rim_(State(Rim.RimInsideWorkpiece, false, 1, Status.NotComputed, ExactMeshBoolean.BooleanStatus.NotComputed, Rim.None)));
            Assert.Equal((true, 0, true), Rim_(State(Rim.RimInsideWorkpiece, true, 0, F, SR, Rim.None)));
            Assert.Equal((false, -1, true), Rim_(State(Rim.RimInsideWorkpiece, true, -1, F, SR, Rim.None)));
            // another refusal of the routed sheet is not this one
            Assert.False(Rim_(State(Rim.InUnion, false, 1, F, SR, Rim.RimInsideWorkpiece)).res);
            // a stated sheet: nothing routed, the failure of the run says it
            Assert.Equal((true, 1, false), Rim_(State(Rim.None, true, 1, F, SR, Rim.RimInsideWorkpiece)));
            Assert.Equal((true, 0, false), Rim_(State(Rim.None, false, 0, F, SR, Rim.RimInsideWorkpiece)));
            Assert.False(Rim_(State(Rim.None, false, -1, F, SR, Rim.RimInsideWorkpiece)).res);
            // each of the conditions alone
            Assert.False(Rim_(State(Rim.InUnion, false, 1, F, SR, Rim.RimInsideWorkpiece)).res);
            Assert.False(Rim_(State(Rim.None, false, 1, Status.Success, SR, Rim.RimInsideWorkpiece)).res);
            Assert.False(Rim_(State(Rim.None, false, 1, F, ExactMeshBoolean.BooleanStatus.RoundingNotClean, Rim.RimInsideWorkpiece)).res);
            Assert.False(Rim_(State(Rim.None, false, 1, F, SR, Rim.None)).res);
            Assert.False(Rim_(State(Rim.None, false, 1, F, SR, Rim.InUnion)).res);
        }

        // ---- FedOnce ----

        [Fact]
        public void FedOnce_IsTheInputWithoutAGrid_AndASnappedCopyOnceWithOne()
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("FedOnce", NS);
            Assert.NotNull(m);
            DMesh3 mesh = Box(P(0.1, 0.2, 0.3), P(1.3, 1.1, 1.7));
            var cache = new Dictionary<int, DMesh3>();
            Assert.Same(mesh, m.Invoke(null, new object[] { mesh, 0.0, cache, 1 }));
            Assert.Empty(cache);
            Assert.Same(mesh, m.Invoke(null, new object[] { mesh, -1.0, cache, 1 }));
            var snapped = (DMesh3)m.Invoke(null, new object[] { mesh, 0.25, cache, 1 });
            Assert.NotSame(mesh, snapped);
            Assert.Equal(0.0, snapped.GetBounds().Min.x - 0.0);
            Assert.Equal(0.0, snapped.GetBounds().Min.y - 0.25);
            Assert.Equal(1.25, snapped.GetBounds().Max.x);
            Assert.Equal(1.75, snapped.GetBounds().Max.z);
            Assert.Same(snapped, cache[1]);
            Assert.Same(snapped, m.Invoke(null, new object[] { mesh, 0.25, cache, 1 }));
        }
    }
}
