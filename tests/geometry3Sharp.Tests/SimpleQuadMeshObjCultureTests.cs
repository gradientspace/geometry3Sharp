using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1826: SimpleQuadMesh.WriteOBJ wrote the positions with the default format in the current culture ("632117,25" under de-DE,
    /// which no OBJ reader takes as 632117.25). The positions are now written as OBJWriter writes them: the shortest text that reads
    /// back exactly, in the invariant culture. This file uses only members that exist before the fix, so that the test can run on the
    /// library without it (WriterFixedFormatTests has more, which need MeshIOUtil.FormatFixed).
    /// </summary>
    public class SimpleQuadMeshObjCultureTests
    {
        static List<Vector3d> Points()
        {
            var pts = new List<Vector3d>();
            for (int k = 0; k < 12; ++k)
                pts.Add(new Vector3d(632117.25 + k * Math.Pow(2, -30) + 0.1 * k, 5712043.5 - k / 3.0, 113.75 + k * 1e-7));
            pts.Add(new Vector3d(-0.1, 1.0 / 3, -1e-9));
            return pts;
        }

        static string WriteQuads(SimpleQuadMesh q)
        {
            string path = Path.Combine(Path.GetTempPath(), "g3_quadobj_" + Guid.NewGuid().ToString("N") + ".obj");
            try {
                var o = WriteOptions.Defaults;
                o.bPerVertexColors = o.bPerVertexNormals = o.bPerVertexUVs = false;
                Assert.Equal(IOCode.Ok, SimpleQuadMesh.WriteOBJ(q, path, o).code);
                return File.ReadAllText(path);
            } finally {
                try { File.Delete(path); } catch (IOException) { }
            }
        }

        [Theory]
        [InlineData("de-DE")]
        [InlineData("fr-FR")]
        [InlineData("ar-SA")]
        public void Positions_AreWrittenInTheInvariantCulture_AndReadBackBitForBit(string culture)
        {
            var q = new SimpleQuadMesh();
            q.Initialize(false, false, false);
            List<Vector3d> pts = Points();
            foreach (Vector3d p in pts) q.AppendVertex(new NewVertexInfo(p));
            for (int k = 1; k + 2 < pts.Count; k += 2) q.AppendQuad(0, k, k + 1, k + 2);
            CultureInfo saved = Thread.CurrentThread.CurrentCulture;
            string text;
            try {
                Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
                text = WriteQuads(q);
            } finally {
                Thread.CurrentThread.CurrentCulture = saved;
            }
            string[] v = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith("v ")).ToArray();
            Assert.Equal(pts.Count, v.Length);
            for (int i = 0; i < pts.Count; ++i) {
                string[] tok = v[i].Split(' ');
                Assert.Equal(4, tok.Length);
                for (int j = 0; j < 3; ++j) {
                    Assert.True(ExactDecimal.TryParseDouble(tok[j + 1], out double back), v[i]);
                    Assert.True(BitConverter.DoubleToInt64Bits(pts[i][j]) == BitConverter.DoubleToInt64Bits(back), pts[i][j].ToString("R", CultureInfo.InvariantCulture) + " -> " + v[i]);
                }
            }
        }
    }
}
