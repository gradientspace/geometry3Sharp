using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;

namespace g3
{
	/// <summary>
	/// Write ascii OFF mesh format https://en.wikipedia.org/wiki/OFF_(file_format)
	/// OFF only stores one mesh, so all input meshes are combined. Coordinates are written with
	/// options.RealPrecisionDigits decimals (the exact decimal value rounded to the nearest, ties to even, as "F" on .NET 10: the same text
	/// on every framework; a coordinate reads back exactly where the decimals give 17 significant digits, eg |x| &gt;= 10 with the
	/// default 15).
	/// Only positions and triangles are written.
	/// The BinaryWriter overload returns FormatNotSupportedError.
	/// </summary>
    public class OFFWriter : IMeshWriter
    {
 

        public IOWriteResult Write(BinaryWriter writer, List<WriteMesh> vMeshes, WriteOptions options)
        {
            return new IOWriteResult(IOCode.FormatNotSupportedError, "binary write not supported for OFF format");
        }



        public IOWriteResult Write(TextWriter writer, List<WriteMesh> vMeshes, WriteOptions options)
        {
            IOWriteResult nonFinite;
            if (MeshIOUtil.CheckFinite(vMeshes, options, false, false, false, out nonFinite) == false)
                return nonFinite;      // a coordinate that is not finite: the file would be unusable (#1873)
            int N = vMeshes.Count;

            writer.WriteLine("OFF");

            // the fixed format of every framework (.NET Framework's "F" keeps only 15 significant digits, #1826)
            int digits = options.RealPrecisionDigits;
            string three_floats(Vector3d p) =>
                MeshIOUtil.FormatFixed(p.x, digits) + " " + MeshIOUtil.FormatFixed(p.y, digits) + " " + MeshIOUtil.FormatFixed(p.z, digits);

            int nTotalV = 0, nTotalT = 0, nTotalE = 0;

			// OFF only supports one mesh, so have to collapse all input meshes
			// into a single list, with mapping for triangles
			// [TODO] can skip this if input is a single mesh!
            int[][] mapV = new int[N][];
            for ( int mi = 0; mi < N; ++mi ) {
                nTotalV += vMeshes[mi].Mesh.VertexCount;
                nTotalT += vMeshes[mi].Mesh.TriangleCount;
                nTotalE += 0;
                mapV[mi] = new int[vMeshes[mi].Mesh.MaxVertexID];
            }
            writer.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0} {1} {2}", nTotalV, nTotalT, nTotalE));


            // write all vertices, and construct vertex re-map
            int vi = 0;
            for (int mi = 0; mi < N; ++mi) {
                IMesh mesh = vMeshes[mi].Mesh;
                if (options.ProgressFunc != null)
                    options.ProgressFunc(mi, 2*(N - 1));
                foreach (int vid in mesh.VertexIndices()) {
                    Vector3d v = mesh.GetVertex(vid);
                    writer.WriteLine(three_floats(v));
                    mapV[mi][vid] = vi;
                    vi++;
                }
            }

            // write all triangles
            for (int mi = 0; mi < N; ++mi) {
                IMesh mesh = vMeshes[mi].Mesh;
                if (options.ProgressFunc != null)
                    options.ProgressFunc(N + mi, 2*(N - 1));

                foreach ( int ti in mesh.TriangleIndices() ) {
                    Index3i t = mesh.GetTriangle(ti);
                    t[0] = mapV[mi][t[0]];
                    t[1] = mapV[mi][t[1]];
                    t[2] = mapV[mi][t[2]];
                    writer.WriteLine(string.Format(CultureInfo.InvariantCulture, "3 {0} {1} {2}", t[0], t[1], t[2]));
                }
            }

            return new IOWriteResult(IOCode.Ok, "");
        }


    }
}
