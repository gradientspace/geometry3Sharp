using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786 (API pass, PR 3): options and inputs that were accepted silently, refused with the wrong status, or failed with a message
    /// that did not name the cause, in MeshOffset, RemeshQualityPass, SparseCholesky / SparseHermitianCholesky, GLTFReader, PassageWrap,
    /// PointCloudSurface, TerrainSafetyLines, TetMeshImprover and BooleanVolumeGradient. Uses only members that exist before the fix (the
    /// new Error members are tested in ApiPassErrorStringTests).
    /// </summary>
    public class ApiPassValidationTests
    {
        static DMesh3 Box() => new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.35, 0.25)) }.Generate().MakeDMesh();

        // ---- MeshOffset: a negative split depth, a NaN or -infinity cell size, a Distance above 2^900 are InvalidParameters
        [Theory]
        [InlineData("MaxBandSplitDepth")]
        [InlineData("CellSizeNaN")]
        [InlineData("CellSizeNegInf")]
        [InlineData("HugeDistance")]
        public void MeshOffset_InvalidParameters(string what)
        {
            var o = new MeshOffset(Box(), 0.1);
            switch (what) {
                case "MaxBandSplitDepth": o.MaxBandSplitDepth = -1; break;
                case "CellSizeNaN": o.CellSize = double.NaN; break;
                case "CellSizeNegInf": o.CellSize = double.NegativeInfinity; break;
                case "HugeDistance": o.Distance = Math.Pow(2, 901); break;
            }
            Assert.False(o.Compute());
            Assert.Equal(MeshOffset.Status.InvalidParameters, o.ResultStatus);
            Assert.Null(o.Result);
        }

        // ---- RemeshQualityPass: options that gave a silent Unchanged (or no splits) are InvalidInput
        [Theory]
        [InlineData("TargetMinAngleDegrees", double.NaN)]
        [InlineData("TargetMinAngleDegrees", -1.0)]
        [InlineData("CreaseAngleDegrees", double.NaN)]
        [InlineData("CreaseAngleDegrees", 200.0)]
        [InlineData("MaxTriangleGrowth", double.NaN)]
        [InlineData("MaxTriangleGrowth", -0.1)]
        [InlineData("MaxPasses", -1.0)]
        public void RemeshQualityPass_InvalidOption_IsInvalidInput(string option, double value)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 6 }.Generate().MakeDMesh();
            var pass = new RemeshQualityPass(new DMesh3(m), m) { MaxDeviation = 0.01 };
            switch (option) {
                case "TargetMinAngleDegrees": pass.TargetMinAngleDegrees = value; break;
                case "CreaseAngleDegrees": pass.CreaseAngleDegrees = value; break;
                case "MaxTriangleGrowth": pass.MaxTriangleGrowth = value; break;
                case "MaxPasses": pass.MaxPasses = (int)value; break;
            }
            Assert.Equal(RemeshQualityStatus.InvalidInput, pass.Compute().Status);
        }

        // ---- the sparse Cholesky solvers: a non-finite entry is named (it was "not positive definite (pivot NaN)"); a Hermitian
        // diagonal with an imaginary part is refused (its imaginary part was dropped, IsValid true)
        [Fact]
        public void SparseCholesky_NonFiniteEntry_IsNamed()
        {
            var c = new SparseCholesky(3);
            c.Add(0, 0, 4); c.Add(1, 1, 4); c.Add(2, 2, 4); c.Add(1, 0, double.NaN);
            Assert.False(c.Factorize());
            Assert.Contains("(1,0) is not finite", c.Error);
            var h = new SparseHermitianCholesky(3);
            h.Add(0, 0, 4, 0); h.Add(1, 1, 4, 0); h.Add(2, 2, 4, 0); h.Add(2, 1, 1, double.PositiveInfinity);
            Assert.False(h.Factorize());
            Assert.Contains("is not finite", h.Error);
        }

        [Theory]
        [InlineData(5.0)]
        [InlineData(-5.0)]
        [InlineData(double.NaN)]
        public void SparseHermitianCholesky_ImaginaryDiagonal_IsRefused(double im)
        {
            var h = new SparseHermitianCholesky(2);
            h.Add(0, 0, 4, 0); h.Add(1, 1, 4, im); h.Add(1, 0, 1, 0.5);
            Assert.False(h.Factorize());
            Assert.False(h.IsValid);
            Assert.NotNull(h.Error);
            // imaginary parts that sum to 0 are fine
            var ok = new SparseHermitianCholesky(2);
            ok.Add(0, 0, 4, 0); ok.Add(1, 1, 3, 0.5); ok.Add(1, 1, 1, -0.5); ok.Add(1, 0, 1, 0.5);
            Assert.True(ok.Factorize(), ok.Error);
        }

        // ---- GLTFReader: untrusted input gives no partial output, and float indices are refused
        static string Gltf(string meshes, string nodes, string scene, float[] pos, byte[] indexBytes, int indexType)
        {
            var bytes = new List<byte>();
            foreach (float f in pos) bytes.AddRange(BitConverter.GetBytes(f));
            int posLen = bytes.Count;
            bytes.AddRange(indexBytes);
            while (bytes.Count % 4 != 0) bytes.Add(0);
            string uri = "data:application/octet-stream;base64," + Convert.ToBase64String(bytes.ToArray());
            string I(double x) => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            int nv = pos.Length / 3;
            return "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":" + bytes.Count + ",\"uri\":\"" + uri + "\"}],"
                + "\"bufferViews\":[{\"buffer\":0,\"byteOffset\":0,\"byteLength\":" + posLen + "},{\"buffer\":0,\"byteOffset\":" + posLen + ",\"byteLength\":" + indexBytes.Length + "}],"
                + "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":" + nv + ",\"type\":\"VEC3\"},"
                + "{\"bufferView\":1,\"componentType\":" + indexType + ",\"count\":3,\"type\":\"SCALAR\"}],"
                + "\"meshes\":[" + meshes + "]" + (nodes != null ? ",\"nodes\":[" + nodes + "]" : "") + (scene != null ? ",\"scenes\":[{\"nodes\":[" + scene + "]}],\"scene\":0" : "") + "}";
        }
        static readonly float[] Tri = { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
        static byte[] U16(params ushort[] i) => i.SelectMany(BitConverter.GetBytes).ToArray();
        const string Prim = "{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}";

        static (IOReadResult r, DMesh3Builder b) Read(string json)
        {
            var b = new DMesh3Builder();
            var r = new GLTFReader().Read(new MemoryStream(Encoding.UTF8.GetBytes(json)), ReadOptions.Defaults, b);
            return (r, b);
        }

        [Fact]
        public void Gltf_ValidFile_Reads()
        {
            var (r, b) = Read(Gltf(Prim, "{\"mesh\":0},{\"mesh\":0}", "0,1", Tri, U16(0, 1, 2), 5123));
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Equal(2, b.Meshes.Count);
        }

        [Fact]
        public void Gltf_AnInvalidMeshIndexAfterAValidOne_AppendsNothing()
        {
            var (r, b) = Read(Gltf(Prim, "{\"mesh\":0},{\"mesh\":7}", "0,1", Tri, U16(0, 1, 2), 5123));
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Empty(b.Meshes);
        }

        [Fact]
        public void Gltf_ANonFinitePositionInTheSecondInstance_AppendsNothing()
        {
            // the second instance scales by NaN: its positions are not finite after the node transform
            var (r, b) = Read(Gltf(Prim, "{\"mesh\":0},{\"mesh\":0,\"scale\":[1,\"NaN\",1]}".Replace("\"NaN\"", "1e400"), "0,1", Tri, U16(0, 1, 2), 5123));
            Assert.NotEqual(IOCode.Ok, r.code);
            Assert.Contains("finite", r.message);     // (not a parse failure of 1e400, which would refuse before any append on the old code too)
            Assert.Empty(b.Meshes);
        }

        [Fact]
        public void Gltf_FloatIndices_AreRefused()
        {
            byte[] idx = new[] { 0f, 1f, 2.7f }.SelectMany(BitConverter.GetBytes).ToArray();
            var (r, b) = Read(Gltf(Prim, null, null, Tri, idx, 5126));
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Contains("componentType", r.message);
            Assert.Empty(b.Meshes);
        }

        [Fact]
        public void Gltf_NullStreamOrBuilder_IsNamed()
        {
            IOReadResult r = new GLTFReader().Read(null, ReadOptions.Defaults, new DMesh3Builder());
            Assert.NotEqual(IOCode.Ok, r.code);
            Assert.Contains("stream is null", r.message);
            r = new GLTFReader().Read(new MemoryStream(Encoding.UTF8.GetBytes(Gltf(Prim, null, null, Tri, U16(0, 1, 2), 5123))), ReadOptions.Defaults, null);
            Assert.Contains("builder is null", r.message);
        }

        // ---- PassageWrap: a cancel says so in Error; MaxAlphaLimit NaN is InvalidPins (it was ignored); a finite coordinate whose sum
        // overflows is reported as out of range, not as non-finite
        static PassageWrap Wrap(DMesh3 mesh, Action<PassageWrap> setup)
        {
            var w = new PassageWrap(mesh) { Pins = { new PassagePin(PassageWrapTests.Axis("cross"), 0.05 * 3) }, MaxThreads = 1 };
            setup(w);
            w.Compute();
            return w;
        }

        [Fact]
        public void PassageWrap_CancelAndNaNLimit_AreNamed()
        {
            DMesh3 part = PassageWrapTests.Part("cross");
            PassageWrap c = Wrap(part, w => w.CancelF = () => true);
            Assert.Equal(PassageWrap.PassageStatus.Cancelled, c.Status);
            Assert.Equal("cancelled", c.Error);
            PassageWrap n = Wrap(part, w => w.MaxAlphaLimit = double.NaN);
            Assert.Equal(PassageWrap.PassageStatus.InvalidPins, n.Status);
            Assert.Contains("MaxAlphaLimit", n.Error);
            DMesh3 big = new DMesh3(part);
            int v0 = big.VertexIndices().First();
            big.SetVertex(v0, new Vector3d(1.7e308, 1.7e308, 0));
            PassageWrap h = Wrap(big, w => { });
            Assert.Equal(PassageWrap.PassageStatus.InvalidInput, h.Status);
            Assert.DoesNotContain("non-finite", h.Error);
        }

        // ---- PointCloudSurface: the InvalidOptions message names the option (it named four of six, none specifically)
        [Theory]
        [InlineData("CoverFactor")]
        [InlineData("MaxUncoveredFraction")]
        [InlineData("HoleFactor")]
        public void PointCloudSurface_InvalidOption_IsNamed(string option)
        {
            var s = new PointCloudSurface(AlphaWrapPointCloudTests.Torus(200, 1));
            switch (option) {
                case "CoverFactor": s.CoverFactor = 0; break;
                case "MaxUncoveredFraction": s.MaxUncoveredFraction = -1; break;
                case "HoleFactor": s.HoleFactor = double.NaN; break;
            }
            Assert.False(s.Compute());
            Assert.Equal(PointCloudSurface.SurfaceStatus.InvalidOptions, s.Status);
            Assert.Contains(option, s.Error);
        }

        // ---- TerrainSafetyLines: a null terrain or a source id that is not a vertex is InvalidInput (they threw); a SteinerPoints whose
        // graph overflows int is TooLarge (it threw OverflowException, Failed)
        static DMesh3 Square()
        {
            DMesh3 m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(100, 0, 0));
            int c = m.AppendVertex(new Vector3d(100, 100, 0)), d = m.AppendVertex(new Vector3d(0, 100, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            return m;
        }

        [Fact]
        public void TerrainSafetyLines_NullTerrainAndBadSourceVertex_AreInvalidInput()
        {
            var nul = new TerrainSafetyLines(null, new[] { new List<Vector3d> { new Vector3d(50, 50, 0) } }, 10);
            Assert.False(nul.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.InvalidInput, nul.Status);
            var bad = new TerrainSafetyLines(Square(), new[] { 0, 99 }, 10);
            Assert.False(bad.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.InvalidInput, bad.Status);
        }

        [Fact]
        public void TerrainSafetyLines_HugeSteinerPoints_IsTooLarge()
        {
            var s = new TerrainSafetyLines(Square(), new[] { new List<Vector3d> { new Vector3d(50, 50, 0) } }, 10) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, SteinerPoints = int.MaxValue / 2, MaxSteinerPoints = int.MaxValue };
            Assert.False(s.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.TooLarge, s.Status);
            Assert.Empty(s.Lines);
        }

        // ---- TetMeshImprover: a second Run counted on top of the first (its passes, the visit budget)
        [Fact]
        public void TetMeshImprover_SecondRun_HasItsOwnCounts()
        {
            var tm = new MeshTetrahedralization(TetMeshingStage2Tests.Input("sphere")) { Improve = false, RelativeAlpha = TetMeshingStage2SplitTests.MechanismAlpha };
            Assert.True(tm.Compute());
            // a visit budget that the first Run spends: before, the second Run kept the spent cap (it did nothing) and added its
            // counts to the first's
            var imp = new TetMeshImprover(tm.Result) { TargetDegrees = 89, MaxPasses = 3, RescuePasses = 0, MaxVisits = 50 };
            imp.Run();
            Assert.Equal(1, imp.Counts["work_cap_reached"]);
            Assert.Equal(50, imp.Visits);
            // the second Run equals a first Run of a fresh improver on the improved mesh
            var fresh = new TetMeshImprover(imp.Result()) { TargetDegrees = 89, MaxPasses = 3, RescuePasses = 0, MaxVisits = 50 };
            imp.Run();
            fresh.Run();
            Assert.Equal(fresh.Visits, imp.Visits);
            Assert.True(imp.Visits > 0);
            foreach (var kv in fresh.Counts)
                Assert.True(imp.Counts.TryGetValue(kv.Key, out long v) && v == kv.Value, kv.Key + ": " + kv.Value + " expected");
            Assert.Equal(fresh.Counts.Count, imp.Counts.Count);
            Assert.Null(TetMeshQuality.NotValidReason(imp.Result()));
        }

        // ---- BooleanVolumeGradient: after a failed Compute the moment getters name the failure, not a flag that was set
        [Fact]
        public void BooleanVolumeGradient_MomentAfterAFailedCompute_NamesTheFailure()
        {
            DMesh3 a = Box(), b = Box();
            MeshTransforms.Translate(b, new Vector3d(0.1, 0.1, 0.1));
            var boolean = new ExactMeshBoolean(a, b, ExactMeshBoolean.Operations.Union) { RetainClassification = false };
            Assert.True(boolean.Compute(), boolean.Error);
            var g = new BooleanVolumeGradient(boolean) { ComputeFirstMoment = true };
            Assert.False(g.Compute());
            var e = Assert.Throws<InvalidOperationException>(() => g.CenterOfMassGradient(0, out _));
            Assert.Contains("failed", e.Message);
            Assert.Contains("RetainClassification", e.Message);
        }

        // a null Points threw a NullReferenceException; Compute() refuses it like the other inputs (#1786)
        [Fact]
        public void ClothSimulationFilter_NullPoints_ReturnsFalse()
        {
            var c = new ClothSimulationFilter(null);
            Assert.False(c.Compute());
            Assert.Null(c.IsGround);
        }

        // a null mesh threw a NullReferenceException (#1786)
        [Fact]
        public void MeshPrincipalCurvature_NullMesh_ThrowsArgumentNull()
        {
            Assert.Equal("mesh", Assert.Throws<ArgumentNullException>(() => MeshPrincipalCurvature.Compute(null)).ParamName);
        }
    }
}
