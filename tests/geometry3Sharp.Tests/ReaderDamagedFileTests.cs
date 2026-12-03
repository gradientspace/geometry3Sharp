using System.Collections.Generic;
using System.IO;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Damaged OBJ, OFF and PLY files are refused with a read error that names the line (or face), and leave no mesh in the
    /// builder (#1869, #1871; docs/qa/io-robustness-matrix.md H1, H4, H5). Before, an unreadable vertex line was skipped
    /// (so every later vertex index shifted) and faces with a missing or out-of-range vertex were dropped, both with status Ok.
    /// The positive controls read valid files of the same shapes.
    /// </summary>
    public class ReaderDamagedFileTests
    {
        static IOReadResult Read(string text, string extension, out DMesh3Builder builder)
        {
            builder = new DMesh3Builder();
            StandardMeshReader reader = new StandardMeshReader() { MeshBuilder = builder };
            return reader.Read(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(text)), extension, ReadOptions.Defaults);
        }

        static void AssertRefused(string text, string extension, string messagePart)
        {
            IOReadResult r = Read(text, extension, out DMesh3Builder builder);
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Contains(messagePart, r.message);
            Assert.Empty(builder.Meshes);       // no partial mesh after a failed read
        }

        const string ObjVertices = "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\n";

        // ---- OBJ ----

        [Theory]
        [InlineData("v 1,5 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nf 2 3 4\nf 1 2 3\n", "line 1")]      // the issue's repro: decimal comma
        [InlineData("v 0 0 0\nv 1 2\nv 0 1 0\nv 0 0 1\nf 1 3 4\n", "line 2")]                   // too few coordinates
        [InlineData("v 0 0 0\nv 1 0 x\nv 0 1 0\nv 0 0 1\nf 1 3 4\n", "line 2")]                 // not a number
        [InlineData("v 0 0 0 1 0,5 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nf 1 2 3\n", "line 1")]         // bad colour
        [InlineData("v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nvn 0 1\nf 1 2 3\n", "line 5")]        // short normal
        [InlineData("v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nvn 0,5 0 1\nf 1 2 3\n", "line 5")]    // bad normal value
        [InlineData("v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nvt 0,25 0\nf 1 2 3\n", "line 5")]     // bad UV value
        public void OBJ_UnreadableVertexNormalOrUVLine_IsAnErrorNamingTheLine(string text, string line)
        {
            AssertRefused(text, "obj", line);
        }

        [Theory]
        [InlineData("f 1 2\n", "line 5")]                // fewer than 3 vertices
        [InlineData("f 1 2 x\n", "line 5")]              // not an index
        [InlineData("f 1 2 3 y\n", "line 5")]
        [InlineData("f 0 1 2\n", "line 5")]              // index 0
        [InlineData("f 1 2 5\n", "line 5")]              // beyond the 4 vertices
        [InlineData("f 1 2 3 4 9\n", "line 5")]          // a polygon with one bad index
        [InlineData("f 1 2 2147483647\n", "line 5")]
        [InlineData("f -5 -2 -1\n", "line 5")]           // a relative index before the first vertex
        [InlineData("f 1/1/1 2/1/1 7/1/1\n", "line 5")]
        public void OBJ_BadFace_IsAnErrorNamingTheLine(string face, string line)
        {
            AssertRefused(ObjVertices + face + "f 1 2 3\n", "obj", line);
        }

        [Fact]
        public void OBJ_ValidFiles_StillRead()
        {
            // quad, relative indices, v/vt/vn forms, a vertex with colour, a 5-token vertex (homogeneous w), a short vt
            string text = "v 0 0 0\nv 1 0 0 0.5 0.5 0.5\nv 1 1 0\nv 0 1 0\nv 0 0 1 2\nvt 0.5\nvt 0 0\nvn 0 0 1\n" +
                          "f 1 2 3 4\nf -4 -3 -1\nf 1/1/1 2/2/1 5/2/1\n";
            IOReadResult r = Read(text, "obj", out DMesh3Builder builder);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Single(builder.Meshes);
            Assert.Equal(4, builder.Meshes[0].TriangleCount);       // (the quad is 2 triangles; v/vt/vn faces split vertices, so no vertex count)
        }

        [Theory]
        [InlineData("f 1 2 3 # note\nf 1 3 4\n")]             // a comment after a face
        [InlineData("f 1 2 3#note\nf 1 3 4 # 5 6\n")]         // attached to the last index, and holding numbers
        [InlineData("f 1 2 3\n  f 1 3 4   # x\n")]            // indented line
        public void OBJ_TrailingComment_OnAFaceLine_IsNotPartOfTheLine(string faces)
        {
            IOReadResult r = Read(ObjVertices + faces, "obj", out DMesh3Builder builder);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Equal(2, builder.Meshes[0].TriangleCount);
        }

        [Fact]
        public void OBJ_TrailingComment_OnAVertexLine_IsNotPartOfTheLine()
        {
            IOReadResult r = Read("v 0 0 0 # origin\nv 1 0 0 # x\nv 0 1 0\nv 0 0 1 # 7 8 9\nf 1 2 3\nf 1 3 4\n", "obj", out DMesh3Builder builder);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Equal(4, builder.Meshes[0].VertexCount);
            Assert.Equal(2, builder.Meshes[0].TriangleCount);
        }

        // ---- OFF ----

        const string OffVertices = "OFF\n4 2 0\n0 0 0\n1 0 0\n0 1 0\n0 0 1\n";

        [Fact]
        public void OFF_FewerFacesThanDeclared_IsAnError()
        {
            AssertRefused("OFF\n4 4 0\n0 0 0\n1 0 0\n0 1 0\n0 0 1\n3 0 1 2\n3 0 2 3\n", "off", "specified 4 faces but only found 2");
        }

        [Theory]
        [InlineData("3 0 2 4\n3 0 1 2\n", "line 7")]         // index beyond the vertices
        [InlineData("3 0 -1 2\n3 0 1 2\n", "line 7")]        // negative index
        [InlineData("3 0 1\n3 0 1 2\n", "line 7")]           // too few indices on the line
        [InlineData("2 0 1\n3 0 1 2\n", "line 7")]           // a polygon with 2 vertices
        [InlineData("3 0 1 x\n3 0 1 2\n", "line 7")]         // not an index
        [InlineData("x 0 1 2\n3 0 1 2\n", "line 7")]         // not a count
        public void OFF_BadFace_IsAnErrorNamingTheLine(string faces, string line)
        {
            AssertRefused(OffVertices + faces, "off", line);
        }

        [Fact]
        public void OFF_NulCharacterInTheVertices_IsABadLineNotTheEndOfTheFile()
        {
            // Peek() returns 0 for a NUL character: "> 0" ended the read there and reported "found 2 vertices"
            AssertRefused("OFF\n4 1 0\n0 0 0\n1 0 0\n\0\n0 0 1\n3 0 1 2\n", "off", "invalid OFF vertex line");
        }

        [Fact]
        public void OFF_ValidFile_StillReads()
        {
            IOReadResult r = Read("OFF\n5 2 0\n0 0 0\n1 0 0\n1 1 0\n0 1 0\n0 0 1\n4 0 1 2 3\n3 0 1 4 0.5 0.5 0.5\n", "off", out DMesh3Builder builder);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Equal(5, builder.Meshes[0].VertexCount);
            Assert.Equal(3, builder.Meshes[0].TriangleCount);       // the quad is a fan of 2 triangles
        }

        // ---- PLY (ascii) ----

        const string PlyHeader = "ply\nformat ascii 1.0\nelement vertex 4\nproperty float x\nproperty float y\nproperty float z\n" +
                                 "element face 2\nproperty list uchar int vertex_indices\nend_header\n0 0 0\n1 0 0\n0 1 0\n0 0 1\n";

        [Theory]
        [InlineData("3 0 1 9\n3 0 1 2\n", "face 0")]         // index beyond the vertices
        [InlineData("3 0 1 2\n3 0 1 -1\n", "face 1")]        // negative index
        [InlineData("3 0 1 2\n2 0 1\n", "face 1")]           // fewer than 3 vertices
        public void PLY_BadFace_IsAnErrorNamingTheFace(string faces, string face)
        {
            AssertRefused(PlyHeader + faces, "ply", face);
        }

        [Fact]
        public void PLY_TruncatedData_IsAnErrorAndLeavesNoMeshInTheBuilder()
        {
            // the vertices were read and appended before the data ended: the builder kept the partial mesh (1 mesh, vertices)
            AssertRefused(PlyHeader + "3 0 1 2\n", "ply", "unexpected end");
        }

        // a legal PLY may list the face element before the vertex element: the indices refer to the vertices of the whole file
        const string PlyFaceFirst = "ply\nformat ascii 1.0\nelement face 2\nproperty list uchar int vertex_indices\n" +
                                    "element vertex 4\nproperty float x\nproperty float y\nproperty float z\nend_header\n";

        [Fact]
        public void PLY_FaceElementBeforeTheVertexElement_Reads()
        {
            IOReadResult r = Read(PlyFaceFirst + "3 0 1 2\n3 1 2 3\n0 0 0\n1 0 0\n0 1 0\n0 0 1\n", "ply", out DMesh3Builder builder);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Equal(4, builder.Meshes[0].VertexCount);
            Assert.Equal(2, builder.Meshes[0].TriangleCount);
        }

        [Fact]
        public void PLY_FaceElementBeforeTheVertexElement_BadIndexIsStillAnError()
        {
            AssertRefused(PlyFaceFirst + "3 0 1 2\n3 1 2 4\n0 0 0\n1 0 0\n0 1 0\n0 0 1\n", "ply", "face 1 uses vertex 4");
        }

        [Fact]
        public void PLY_ValidFile_StillReads()
        {
            IOReadResult r = Read(PlyHeader + "3 0 1 2\n4 1 2 3 0\n", "ply", out DMesh3Builder builder);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Equal(4, builder.Meshes[0].VertexCount);
            Assert.Equal(3, builder.Meshes[0].TriangleCount);
        }
    }
}
