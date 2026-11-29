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
	//
	// Parse ascii OFF mesh format, into one mesh. Polygons are fan-triangulated, vertex colors are ignored.
	// https://en.wikipedia.org/wiki/OFF_(file_format)
	// Internal; use StandardMeshReader with a .off file.
	// 
    class OFFReader : IMeshReader
    {
        // connect to this to get warning messages
		public event ParsingMessagesHandler warningEvent;

        //int nWarningLevel = 0;      // 0 == no diagnostics, 1 == basic, 2 == crazy
        Dictionary<string, int> warningCount = new Dictionary<string, int>();


        public IOReadResult Read(BinaryReader reader, ReadOptions options, IMeshBuilder builder)
        {
            return new IOReadResult(IOCode.FormatNotSupportedError, "binary read not supported for OFF format");
        }

        public IOReadResult Read(TextReader reader, ReadOptions options, IMeshBuilder builder)
        {
			// format is:
			//
			// OFF
			// VCOUNT TCOUNT     (2 ints)
			// x y z
			// ...
			// 3 va vb vc
			// ...
			//

            // header: [ST][C][N]OFF (texture coordinates, colors, normals follow the vertex coordinates and are
            // ignored), optionally after comment lines and with the counts on the same line. 4OFF / nOFF (other
            // dimensions) and binary OFF are not supported.
            int nLines = 0;
            string[] header = null;
            while (reader.Peek() >= 0) {
                string line = reader.ReadLine();
                nLines++;
                string[] tokens = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0 || tokens[0].StartsWith("#"))
                    continue;
                header = tokens;
                break;
            }
            if (header == null || header[0].EndsWith("OFF") == false
                || header[0].Substring(0, header[0].Length - 3).Any(ch => "STCN".IndexOf(ch) < 0))
                return new IOReadResult(IOCode.FileParsingError, "ascii OFF file must start with an OFF header ([ST][C][N]OFF)");
            if (header.Length > 1 && header[1] == "BINARY")
                return new IOReadResult(IOCode.FormatNotSupportedError, "binary OFF is not supported");

            int nVertexCount = 0;
            int nTriangleCount = 0;

            string[] counts = header.Length >= 3 ? header.Skip(1).ToArray() : null;
            while (counts == null && reader.Peek() >= 0) {
                string line = reader.ReadLine();
                nLines++;
                string[] tokens = line.Split( (char[])null , StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0)
                    continue;

                if (tokens[0].StartsWith("#"))
                    continue;

                if ( tokens.Length < 2 || tokens.Length > 3 )
                    return new IOReadResult(IOCode.FileParsingError, "first non-comment line of OFF must be vertex/tri/edge counts, found: " + line);
                counts = tokens;
            }
            if (counts == null)
                return new IOReadResult(IOCode.FileParsingError, "OFF file has no vertex/tri/edge counts");
            nVertexCount = int.Parse(counts[0], CultureInfo.InvariantCulture);
            nTriangleCount = int.Parse(counts[1], CultureInfo.InvariantCulture);
            //int nEdgeCount = int.Parse(counts[2], CultureInfo.InvariantCulture);


            // vertices and triangles are collected first and given to the builder once the whole file has been read, so that a read
            // that fails leaves no partial mesh in the builder (the counts of the header are not used to allocate)
            var vertices = new List<double>();
            var triangles = new List<int>();

            int vi = 0;
            while ( vi < nVertexCount && reader.Peek() >= 0 ) {
                string line = reader.ReadLine();
                nLines++;
                string[] tokens = line.Split( (char[])null , StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0)
                    continue;

                if (tokens[0].StartsWith("#"))
                    continue;

                // further values on the line (normal, color, texture coordinates) are ignored
                if ( tokens.Length < 3 )
                    return new IOReadResult(IOCode.FileParsingError, "found invalid OFF vertex line: " + line);

                double x = MeshIOUtil.ParseDouble(tokens[0]);
                double y = MeshIOUtil.ParseDouble(tokens[1]);
                double z = MeshIOUtil.ParseDouble(tokens[2]);
                if (ReadOptions.RejectsPosition(options, x, y, z))
                    return ReadOptions.NonFinitePosition(x, y, z);
                vertices.Add(x); vertices.Add(y); vertices.Add(z);
                vi++;
            }
            if (vi < nVertexCount)
                return new IOReadResult(IOCode.FileParsingError,
                    string.Format("File specified {0} vertices but only found {1}", nVertexCount, vi));


            int ti = 0;
            while ( ti < nTriangleCount && reader.Peek() >= 0 ) {
                string line = reader.ReadLine();
                nLines++;
                string[] tokens = line.Split( (char[])null , StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0)
                    continue;

                if (tokens[0].StartsWith("#"))
                    continue;

                // a face line that cannot be read, or names a vertex the file does not have, is an error: skipping it would
                // return a mesh that lacks a face with status Ok
                int nV;
                if ( tokens.Length < 4 || int.TryParse(tokens[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out nV) == false
                        || nV < 3 || nV > tokens.Length - 1 )      // (not nV + 1: overflows for nV = int.MaxValue)
                    return new IOReadResult(IOCode.FileParsingError, "OFF line " + nLines + ": invalid face line: " + line);

                // polygons with more than 3 vertices are triangulated as a fan
                int[] poly = new int[nV];
                for (int j = 0; j < nV; ++j) {
                    if (int.TryParse(tokens[j + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out poly[j]) == false)
                        return new IOReadResult(IOCode.FileParsingError, "OFF line " + nLines + ": invalid vertex index in face line: " + line);
                    if (poly[j] < 0 || poly[j] >= nVertexCount)
                        return new IOReadResult(IOCode.FileParsingError, string.Format(
                            "OFF line {0}: a face uses vertex {1}, the file has {2} vertices", nLines, poly[j], nVertexCount));
                }
                for (int j = 1; j + 1 < nV; ++j) {
                    triangles.Add(poly[0]); triangles.Add(poly[j]); triangles.Add(poly[j + 1]);
                }
                ti++;
            }
            if (ti < nTriangleCount)
                return new IOReadResult(IOCode.FileParsingError,
                    string.Format("File specified {0} faces but only found {1}", nTriangleCount, ti));

            builder.AppendNewMesh(false, false, false, false);
            for (int k = 0; k < vertices.Count; k += 3)
                builder.AppendVertex(vertices[k], vertices[k + 1], vertices[k + 2]);
            for (int k = 0; k < triangles.Count; k += 3)
                builder.AppendTriangle(triangles[k], triangles[k + 1], triangles[k + 2]);
            
            return new IOReadResult(IOCode.Ok, "");
        }

       

        private void emit_warning(string sMessage)
        {
            string sPrefix = sMessage.Substring(0, 15);
            int nCount = warningCount.ContainsKey(sPrefix) ? warningCount[sPrefix] : 0;
            nCount++; warningCount[sPrefix] = nCount;
            if (nCount > 10)
                return;
            else if (nCount == 10)
                sMessage += " (additional message surpressed)";

            var e = warningEvent;
            if (e != null)
                e(sMessage, null);
        }

    }
}
