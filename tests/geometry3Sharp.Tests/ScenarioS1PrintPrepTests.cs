using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Dogfood scenario S1 of #1786, 3D-print preparation: the union of four procedural parts, a repair, a hollowing inset
    /// (MeshOffset) and the Difference that makes the shell, a gyroid lattice in the cavity (TpmsLattice, its domain a
    /// second inset at 0.6 of the wall so that it reaches into the wall), the union of shell and lattice, and an OBJ round
    /// trip. Every step is checked against the #1786 contract (status, finite, NotCleanReason == ""), over Similarity.All()
    /// (2^k bit for bit), for repeated runs and serial == parallel. Not in here while their issue is open (the pilot's
    /// findings): the UTM frames (#1802: utm and rotated + 1e-3 + utm, the inset has degenerate triangles and TpmsLattice
    /// refuses it), a remesh of the shell (#1801: every pass rolled back) and the STL round trip (#1803: ascii read as float).
    /// </summary>
    public class ScenarioS1PrintPrepTests
    {
        const double Wall = 1.2, PartScale = 0.6;

        static List<DMesh3> Parts() => new List<DMesh3>(new[] {
            ScenarioParts.Box(new Vector3d(0, 0, 0), new Vector3d(40, 30, 10)),
            ScenarioParts.Cylinder(12, 15, 5, 22, 6, 24),
            ScenarioParts.Sphere(new Vector3d(30, 15, 10), 8, 8),
            ScenarioParts.Rotated(ScenarioParts.Box(new Vector3d(18, -4, 2), new Vector3d(26, 34, 8)), new Vector3d(22, 15, 5), Vector3d.AxisZ, 17),
        }.Select(m => { MeshTransforms.Scale(m, PartScale); return m; }));

        sealed class Chain
        {
            public DMesh3 Union, Repaired, Inset, LatticeDomain, Shell, Lattice, Part;
            public double ShellVolume, InsetVolume, UnionVolume, RepairedVolume, LatticeVolume, PartVolume;
            public IEnumerable<(string, DMesh3)> Steps() => new[] {
                ("union", Union), ("repair", Repaired), ("inset", Inset), ("lattice domain", LatticeDomain), ("shell", Shell), ("lattice", Lattice), ("part", Part) };
        }

        static DMesh3 Union(List<DMesh3> parts)
        {
            var union = new SolidBooleanPipeline(parts, ExactMeshBoolean.Operations.Union);
            Assert.True(union.Compute(), union.Error);
            Assert.Equal(SolidBooleanResultKind.Solid, union.Report.ResultKind);
            ScenarioParts.AssertStep("union", union.Result);
            return union.Result;
        }

        static DMesh3 Repair(DMesh3 mesh)
        {
            var repair = new MeshRobustRepair(new DMesh3(mesh));
            Assert.True(repair.Apply(), repair.ResultReason);
            ScenarioParts.AssertStep("repair", repair.Mesh);
            return repair.Mesh;
        }

        static DMesh3 Inset(DMesh3 solid, Similarity s, bool parallel = true, double depth = Wall)
        {
            var inset = new MeshOffset(solid, -s.ApplyLength(depth)) { RelativeCellSize = 0.5, UseParallel = parallel };
            Assert.True(inset.Compute());
            Assert.Equal(MeshOffset.Status.Success, inset.ResultStatus);
            Assert.True(inset.SelfIntersectionFree);
            Assert.True(inset.BandCertified);
            ScenarioParts.AssertStep("inset", inset.Result);
            return inset.Result;
        }

        static DMesh3 Shell(DMesh3 solid, DMesh3 inset)
        {
            var shell = new SolidBooleanPipeline(solid, inset, ExactMeshBoolean.Operations.Difference);
            Assert.True(shell.Compute(), shell.Error);
            Assert.Equal(SolidBooleanResultKind.Solid, shell.Report.ResultKind);
            ScenarioParts.AssertStep("shell", shell.Result);
            return shell.Result;
        }

        // the lattice frame follows the part (Origin, Rotation of s), so the lattice is the same in every frame. Its domain is
        // an inset at 0.6 of the wall: the lattice reaches into the wall and the union fuses it. Clipped to the cavity itself
        // (the inset at the full wall) the lattice only touches the wall, and the exact union pinches where a sheet just
        // reaches it: measured on this part at cell 10, 13 contacts and 11 non-manifold edges (SolidWithContacts), at cells 6,
        // 8, 9 and 12 none (#1786 pilot notes, on the part at full size, wall 1.5, 12 divisions)
        static DMesh3 Lattice(DMesh3 domain, Similarity s, bool parallel = true)
        {
            var lattice = new TpmsLattice() {
                Type = TpmsType.Gyroid, Style = TpmsStyle.Sheet, CellSize = s.ApplyLength(6), Divisions = 10, VolumeFraction = 0.3,
                DomainMesh = domain, Origin = s.Translation, Rotation = s.Rotation, VerifySelfIntersections = true, ParallelCompute = parallel
            };
            lattice.Compute();
            Assert.True(lattice.Status == TpmsStatus.Ok, lattice.Status + ": " + lattice.Message);
            ScenarioParts.AssertStep("lattice", lattice.Mesh);
            return lattice.Mesh;
        }

        static DMesh3 Part(DMesh3 shell, DMesh3 lattice)
        {
            var part = new SolidBooleanPipeline(shell, lattice, ExactMeshBoolean.Operations.Union);
            Assert.True(part.Compute(), part.Error);
            Assert.Equal(SolidBooleanResultKind.Solid, part.Report.ResultKind);
            ScenarioParts.AssertStep("part", part.Result);
            return part.Result;
        }

        // the OBJ round trip (the library's writer and reader, a temp file): the same solid, still clean
        static DMesh3 ObjRoundTrip(DMesh3 part)
        {
            string dir = Path.Combine(Path.GetTempPath(), "g3-scenario-s1-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            DMesh3 back;
            try {
                string f = Path.Combine(dir, "part.obj");
                Assert.Equal(IOCode.Ok, StandardMeshWriter.WriteMesh(f, part, WriteOptions.Defaults).code);
                var builder = new DMesh3Builder();
                Assert.Equal(IOCode.Ok, StandardMeshReader.ReadFile(f, ReadOptions.Defaults, builder).code);
                back = builder.Meshes[0];
            } finally {
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }   // keep the test's own failure
            }
            Assert.Equal(part.VertexCount, back.VertexCount);
            Assert.Equal(part.TriangleCount, back.TriangleCount);
            ScenarioParts.AssertStep("obj", back);
            return back;
        }

        // the chain on the parts transformed by s; every step is asserted on the way
        static Chain Run(Similarity s)
        {
            var c = new Chain();
            c.Union = Union(Parts().Select(p => Invariance.Transformed(p, s)).ToList());
            c.Repaired = Repair(c.Union);
            c.Inset = Inset(c.Repaired, s);
            c.LatticeDomain = Inset(c.Repaired, s, depth: 0.6 * Wall);
            c.Shell = Shell(c.Repaired, c.Inset);
            c.Lattice = Lattice(c.LatticeDomain, s);
            c.Part = Part(c.Shell, c.Lattice);
            double s3 = s.Scale * s.Scale * s.Scale;
            c.UnionVolume = Invariance.Volume(c.Union) / s3;
            c.RepairedVolume = Invariance.Volume(c.Repaired) / s3;
            c.InsetVolume = Invariance.Volume(c.Inset) / s3;
            c.ShellVolume = Invariance.Volume(c.Shell) / s3;
            c.LatticeVolume = Invariance.Volume(c.Lattice) / s3;
            c.PartVolume = Invariance.Volume(c.Part) / s3;
            return c;
        }

        // the identity chain's volumes (measured 2026-11-29); a frame must be within 1e-3 of them
        const double IdentityShellVolume = 1663.5023385961558, IdentityPartVolume = 1997.4238004414558;

        static readonly Lazy<Chain> Identity = new Lazy<Chain>(() => Run(Similarity.Identity));

        // utm and rotated + 1e-3 + utm: #1802 (the inset has degenerate triangles there)
        public static IEnumerable<object[]> Frames() => ScenarioParts.NamesExcept(Similarity.Utm.Name, Similarity.RotatedUtmMillimetre.Name);

        // Slow: each row runs the whole chain in its frame (union, repair, two insets, two Booleans, lattice), 2.5-3.8 s alone (#1928)
        [Trait("Category", "Slow")]
        [Theory]
        [MemberData(nameof(Frames))]
        public void Chain_MeetsTheContract_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            Chain c = Run(s);
            // the volumes add up: shell = solid - inset (an exact boolean of nested solids); the part has the shell and the
            // lattice in the cavity (the lattice's part in the wall is in the shell already)
            // the repair of a clean solid keeps it (the shell and the inset are built from the repaired solid)
            Assert.True(Math.Abs(c.RepairedVolume - c.UnionVolume) <= 1e-12 * c.UnionVolume, $"repair {c.RepairedVolume} vs {c.UnionVolume}");
            Assert.True(Math.Abs(c.ShellVolume - (c.RepairedVolume - c.InsetVolume)) <= 1e-9 * c.RepairedVolume, $"shell {c.ShellVolume} vs {c.RepairedVolume - c.InsetVolume}");
            Assert.True(c.PartVolume < c.ShellVolume + c.LatticeVolume, $"part {c.PartVolume} vs {c.ShellVolume + c.LatticeVolume}");
            Assert.True(c.PartVolume > c.ShellVolume + 0.5 * c.LatticeVolume, $"part {c.PartVolume} vs shell {c.ShellVolume}, lattice {c.LatticeVolume}");
            Assert.True(c.LatticeVolume > 0.1 * c.InsetVolume && c.LatticeVolume < 0.4 * c.InsetVolume, $"lattice {c.LatticeVolume} of {c.InsetVolume}");
            // the same solids in every frame: up to the offset's world-aligned grid (measured 8e-5 of the shell) and the rounding.
            // Against the identity chain's volumes, recorded, so that a frame's test runs one chain (the identity case checks
            // them too); 2^k against the identity chain itself, bit for bit: Pow2Frames_BitForBit
            double frameTol = s == Similarity.Identity ? 1e-12 : 1e-3;     // the identity frame is the recorded run itself
            Assert.True(Math.Abs(c.ShellVolume - IdentityShellVolume) <= frameTol * IdentityShellVolume, $"{s.Name}: shell {c.ShellVolume:R} vs {IdentityShellVolume}");
            Assert.True(Math.Abs(c.PartVolume - IdentityPartVolume) <= frameTol * IdentityPartVolume, $"{s.Name}: part {c.PartVolume:R} vs {IdentityPartVolume}");
        }

        public static IEnumerable<object[]> Pow2Frames() => Similarity.All().Where(f => f.IsExact && f != Similarity.Identity).Select(f => new object[] { f.Name });

        [Theory]
        [MemberData(nameof(Pow2Frames))]
        [Trait("Category", "Slow")]     // two chains (the frame's and the identity's, about 2 s each warm, 8 s cold when run alone)
        public void Pow2Frames_BitForBit(string name)
        {
            Similarity s = Similarity.ByName(name);
            Chain c = Run(s);
            foreach (var ((step, a), (_, b)) in Identity.Value.Steps().Zip(c.Steps(), (x, y) => (x, y)))
                Assert.True(Invariance.GeometricDifference(a, Invariance.MappedBack(b, s)) == "", $"{s.Name} {step}: not bit for bit");
        }

        // the export step: OBJ through the library's writer and reader keeps the clean solid (vertices in double)
        [Fact]
        public void Export_ObjRoundTrip_IsTheSameCleanSolid()
        {
            DMesh3 part = Identity.Value.Part, back = ObjRoundTrip(part);
            Assert.Equal("", Invariance.Difference(part, back));      // OBJ positions are the shortest round-trip digits: exact
        }

        [Fact]
        public void Chain_RepeatedRun_IsBitIdentical()
        {
            Chain a = Identity.Value, b = Run(Similarity.Identity);
            foreach (var ((step, x), (_, y)) in a.Steps().Zip(b.Steps(), (p, q) => (p, q)))
                Assert.True(Invariance.Difference(x, y) == "", step + ": " + Invariance.Difference(x, y));
        }

        // serial == parallel per step, on the identity chain's inputs (the whole chain serial is too slow for the PR tier)
        [Fact]
        public void Inset_SerialEqualsParallel()
        {
            Chain c = Identity.Value;
            Assert.Equal("", Invariance.Difference(c.Inset, Inset(c.Repaired, Similarity.Identity, parallel: false)));
        }

        // the lattice step with the scenario's settings, serial and parallel, on a box domain of 2 x 2 x 2 cells (#1928: on the chain's own
        // domain the serial run took about 5 s alone, and the test also built the shared chain when it ran alone, 9 s in all)
        [Fact]
        public void Lattice_SerialEqualsParallel()
        {
            DMesh3 domain = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(6, 6, 6)), NoSharedVertices = false }.Generate().MakeDMesh();
            DMesh3 parallel = Lattice(domain, Similarity.Identity);
            Assert.True(parallel.TriangleCount > 1000, parallel.TriangleCount + " triangles");
            Assert.Equal("", Invariance.Difference(parallel, Lattice(domain, Similarity.Identity, parallel: false)));
        }

        // one row per Boolean of the chain (the three serial runs in one test took 5.2 s alone, #1928)
        [Theory]
        [InlineData("shell")]
        [InlineData("part")]
        [InlineData("union")]
        public void Booleans_SerialEqualsParallel(string step)
        {
            Chain c = Identity.Value;
            switch (step) {
                case "shell": Assert.Equal("", Invariance.GeometricDifference(c.Shell, ScenarioParts.Serial(() => Shell(c.Repaired, c.Inset)))); break;
                case "part": Assert.Equal("", Invariance.GeometricDifference(c.Part, ScenarioParts.Serial(() => Part(c.Shell, c.Lattice)))); break;
                default:
                    Assert.Equal("union", step);
                    Assert.Equal("", Invariance.GeometricDifference(c.Union, ScenarioParts.Serial(() => Union(Parts()))));
                    break;
            }
        }
    }
}
