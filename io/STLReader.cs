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
    /// Read ASCII/Binary STL file and produce set of meshes.
    /// 
    /// Since STL is just a list of disconnected triangles, by default we try to
    /// merge vertices together. Use .RebuildStrategy to disable this and/or configure
    /// which algorithm is used. If you are using via StandardMeshReader, you can add
    /// .StrategyFlag to ReadOptions.CustomFlags.Integers (value is a Strategy) to set this.
    /// 
    /// Each ascii "solid" becomes one mesh; binary STL is always one mesh. Facet normals are ignored.
    /// Vertices of binary STL are float by the format; vertices of ascii STL are read as double (correctly rounded, invariant
    /// culture), and the welding strategies compare them in double, so a file written with more digits than a float holds
    /// (eg STLWriter's RealPrecisionDigits at large coordinates) keeps them (#1803; before, ascii was read as float too).
    /// What changed with that for ascii files: a coordinate beyond the float range (eg 1e39) is finite now (before: infinity,
    /// refused unless ReadOptions.AllowNonFiniteCoordinates), one below it (eg 1e-46) is no longer 0, and two copies of a
    /// vertex that were written with different digits but round to the same float are two points now (welded only by the
    /// tolerant weld, within WeldTolerance). STLSolid.Vertices still holds the float copy for subclasses; if a subclass
    /// changes it, the build uses the floats. The ascii vertices are held in float and in double until the next Read.
    /// STL has no units. A truncated binary file is read up to the last complete
    /// triangle without error; an ascii file without solids reads Ok with no meshes.
    /// Use the BinaryReader overload for binary STL and the TextReader overload for ascii
    /// (<see cref="STLFormatReader"/> detects which one to use).
    /// 
    /// TODO: document welding strategies. There is no "best" one, they all fail
    /// in some cases, because STL is a stupid and horrible format.
    /// 
    /// STL Binary supports a per-triangle short-int that is usually used to specify color.
    /// However since we do not support per-triangle color in DMesh3, this color
    /// cannot be directly used. Instead of hardcoding behavior, we return the list of shorts
    /// if requested via IMeshBuilder Metadata. Set .WantPerTriAttribs=true or attach flag .PerTriAttribFlag
    /// (in ReadOptions.CustomFlags.Flags). After the read finishes you can get the face color list via:
    ///    DVector&lt;short&gt; colors = Builder.Metadata[0][STLReader.PerTriAttribMetadataName] as DVector&lt;short&gt;;
    /// (for DMesh3Builder, which is the only builder that supports Metadata)
    /// </summary>
    public class STLReader : IMeshReader
    {

        /// <summary>
        /// How vertices of the STL triangle soup are merged into a connected mesh
        /// </summary>
        public enum Strategy
        {
            NoProcessing = 0,           // return triangle soup
            IdenticalVertexWeld = 1,    // merge identical vertices. Logically sensible but doesn't always work on ASCII STL.
            TolerantVertexWeld = 2,     // merge vertices within .WeldTolerance

            AutoBestResult = 3          // try identical weld first, if there are holes then try tolerant weld, and return "best" result
                                        // ("best" is not well-defined...)
        }

        /// <summary>
        /// Which algorithm is used to try to reconstruct mesh topology from STL triangle soup
        /// </summary>
        public Strategy RebuildStrategy = Strategy.AutoBestResult;

        /// <summary>
        /// Vertices within this distance are considered "the same" by welding strategies.
        /// </summary>
        public double WeldTolerance = MathUtil.ZeroTolerancef;


        /// <summary>
        /// Binary STL supports per-triangle integer attribute, which is often used
        /// to store face colors. If this flag is true, we will attach these face
        /// colors to the returned mesh via IMeshBuilder.AppendMetaData
        /// </summary>
        public bool WantPerTriAttribs = false;

        /// <summary>
        /// name argument passed to IMeshBuilder.AppendMetaData
        /// </summary>
        public static string PerTriAttribMetadataName = "tri_attrib";


        /// <summary> connect to this event to get warning messages </summary>
		public event ParsingMessagesHandler warningEvent;


        //int nWarningLevel = 0;      // 0 == no diagnostics, 1 == basic, 2 == crazy
        Dictionary<string, int> warningCount = new Dictionary<string, int>();



        /// <summary> ReadOptions.CustomFlags flag for configuring .RebuildStrategy </summary>
        public const string StrategyFlag = "-stl-weld-strategy";

        /// <summary> ReadOptions.CustomFlags flag for configuring .WantPerTriAttribs </summary>
        public const string PerTriAttribFlag = "-want-tri-attrib";


        void ParseArguments(CommandArgumentSet args)
        {
            if ( args.Integers.ContainsKey(StrategyFlag) ) {
                RebuildStrategy = (Strategy)args.Integers[StrategyFlag];
            }
            if (args.Flags.ContainsKey(PerTriAttribFlag)) {
                WantPerTriAttribs = true;
            }
        }




        protected class STLSolid
        {
            public string Name;
            public DVectorArray3f Vertices = new DVectorArray3f();
            public DVector<short> TriAttribs = null;
        }


        List<STLSolid> Objects;

        // the vertices of the ascii solids in double (#1803), next to their float copy in STLSolid.Vertices (kept as before
        // for subclasses that read it); a solid without an entry (binary, or one made by a subclass) is built from the floats
        Dictionary<STLSolid, DVectorArray3d> doubleVertices = new Dictionary<STLSolid, DVectorArray3d>();

        void append_vertex(float x, float y, float z)
        {
            Objects.Last().Vertices.Append(x, y, z);
        }

        void append_vertex(double x, double y, double z)
        {
            STLSolid solid = Objects.Last();
            solid.Vertices.Append((float)x, (float)y, (float)z);
            DVectorArray3d d;
            if (doubleVertices.TryGetValue(solid, out d) == false) {
                d = new DVectorArray3d();
                doubleVertices[solid] = d;
            }
            d.Append(x, y, z);
        }

        // the double vertices of solid, or null: none (binary, or a solid made by a subclass), or the float copy no longer
        // matches them (a subclass changed solid.Vertices before building: its floats are used, as before #1803)
        DVectorArray3d double_vertices(STLSolid solid)
        {
            DVectorArray3d d;
            if (solid == null || doubleVertices.TryGetValue(solid, out d) == false || d.Count != solid.Vertices.Count)
                return null;
            DVectorArray3f f = solid.Vertices;
            for (int i = 0; i < d.Count; ++i) {
                Vector3d v = d[i];
                Vector3f w = f[i];
                if (((float)v.x).Equals(w.x) == false || ((float)v.y).Equals(w.y) == false || ((float)v.z).Equals(w.z) == false)
                    return null;
            }
            return d;
        }



        // entire data block for stl triangle, that we can directly convert to byte[]
        [StructLayout(LayoutKind.Sequential, Pack=1)]
        struct stl_triangle
        {
            public float nx, ny, nz;
            public float ax, ay, az;
            public float bx, by, bz;
            public float cx, cy, cz;
            public short attrib;
        }


        /// <summary>
        /// Read binary STL (80-byte header, triangle count, 50 bytes per triangle) into one mesh
        /// </summary>
        public IOReadResult Read(BinaryReader reader, ReadOptions options, IMeshBuilder builder)
        {
            if ( options.CustomFlags != null )
                ParseArguments(options.CustomFlags);

            /*byte[] header = */reader.ReadBytes(80);
            int totalTris = reader.ReadInt32();
            if (totalTris < 0)
                return fail("binary STL declares a negative number of triangles (" + totalTris + ")");

            Objects = new List<STLSolid>();
            Objects.Add(new STLSolid());
            doubleVertices.Clear();

            int tri_size = 50;      // bytes
            IntPtr bufptr = Marshal.AllocHGlobal(tri_size);
            stl_triangle tmp = new stl_triangle();
            Type tri_type = tmp.GetType();

            DVector<short> tri_attribs = new DVector<short>();

            int nRead = 0;
            try {
                for (int i = 0; i < totalTris; ++i) {
                    byte[] tri_bytes = reader.ReadBytes(50);
                    if (tri_bytes.Length < 50)
                        break;
                    nRead++;

                    Marshal.Copy(tri_bytes, 0, bufptr, tri_size);
                    stl_triangle tri = (stl_triangle)Marshal.PtrToStructure(bufptr, tri_type);

                    if (ReadOptions.RejectsPosition(options, tri.ax, tri.ay, tri.az))
                        return ReadOptions.NonFinitePosition(tri.ax, tri.ay, tri.az);
                    if (ReadOptions.RejectsPosition(options, tri.bx, tri.by, tri.bz))
                        return ReadOptions.NonFinitePosition(tri.bx, tri.by, tri.bz);
                    if (ReadOptions.RejectsPosition(options, tri.cx, tri.cy, tri.cz))
                        return ReadOptions.NonFinitePosition(tri.cx, tri.cy, tri.cz);
                    append_vertex(tri.ax, tri.ay, tri.az);
                    append_vertex(tri.bx, tri.by, tri.bz);
                    append_vertex(tri.cx, tri.cy, tri.cz);
                    tri_attribs.Add(tri.attrib);
                }

            } catch (Exception e) {
                return new IOReadResult(IOCode.GenericReaderError, "exception: " + e.Message);
            } finally {
                Marshal.FreeHGlobal(bufptr);
            }

            // (nothing has gone to the builder yet: a damaged file leaves no partial mesh)
            if (nRead < totalTris)
                return fail("binary STL declares " + totalTris + " triangles but the file holds only " + nRead + " (the file is truncated or damaged)");

            if (Objects.Count == 1)
                Objects[0].TriAttribs = tri_attribs;

            foreach (STLSolid solid in Objects)
                BuildMesh(solid, builder);

            return new IOReadResult(IOCode.Ok, "");
        }




        /// <summary>
        /// Read ascii STL, one mesh per solid. Throws (FormatException) on unparseable vertex lines;
        /// StandardMeshReader catches this and returns GenericReaderError.
        /// </summary>
        public IOReadResult Read(TextReader reader, ReadOptions options, IMeshBuilder builder)
        {
            if ( options.CustomFlags != null )
                ParseArguments(options.CustomFlags);

            // format is just this, with facet repeated N times:
            //solid "stl_ascii"
            //  facet normal 0.722390830517 -0.572606861591 0.387650430202
            //    outer loop
            //      vertex 0.00659640412778 4.19127035141 -0.244179025292
            //      vertex -0.0458636470139 4.09951019287 -0.281960010529
            //      vertex 0.0286951716989 4.14693021774 -0.350856184959
            //    endloop
            //  endfacet
            //endsolid

            bool in_solid = false;
            bool in_facet = false;
            int vertices_in_facet = 0;
            bool saw_endsolid = false;
            int nTokenLines = 0;
            //bool in_loop = false;
            //int vertices_in_loop = 0;

            Objects = new List<STLSolid>();
            doubleVertices.Clear();

            int nLines = 0;
            while (reader.Peek() >= 0) {

                string line = reader.ReadLine();
                nLines++;
                string[] tokens = line.Split( (char[])null , StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0)
                    continue;

                nTokenLines++;
                if (tokens[0].Equals("vertex", StringComparison.OrdinalIgnoreCase)) {
                    if (tokens.Length < 4)
                        return fail("ASCII STL line " + nLines + ": a vertex needs three numbers");
                    if (in_facet && ++vertices_in_facet > 3)
                        return fail("ASCII STL line " + nLines + ": a facet has more than three vertices");
                    double x = MeshIOUtil.ParseDouble(tokens[1]);
                    double y = MeshIOUtil.ParseDouble(tokens[2]);
                    double z = MeshIOUtil.ParseDouble(tokens[3]);
                    if (ReadOptions.RejectsPosition(options, x, y, z))
                        return ReadOptions.NonFinitePosition(x, y, z);
                    if (Objects.Count == 0) {       // handle bad STL: a vertex before any solid / facet
                        Objects.Add(new STLSolid() { Name = "unknown_solid" });
                        in_solid = true;
                    }
                    append_vertex(x, y, z);

                // [RMS] we don't really care about these lines...
                //} else if (tokens[0].Equals("outer", StringComparison.OrdinalIgnoreCase)) {
                //    in_loop = true;
                //    vertices_in_loop = 0;

                //} else if (tokens[0].Equals("endloop", StringComparison.OrdinalIgnoreCase)) {
                //    in_loop = false;
                        

                } else if (tokens[0].Equals("facet", StringComparison.OrdinalIgnoreCase)) {
                    if ( in_solid == false ) {      // handle bad STL
                        Objects.Add(new STLSolid() { Name = "unknown_solid" });
                        in_solid = true;
                    }
                    if (in_facet && vertices_in_facet != 3)
                        return fail("ASCII STL line " + nLines + ": the facet before it has " + vertices_in_facet + " vertices, not three");
                    in_facet = true;
                    vertices_in_facet = 0;
                    // ignore facet normal

                } else if (tokens[0].Equals("endfacet", StringComparison.OrdinalIgnoreCase)) {
                    if (in_facet && vertices_in_facet != 3)
                        return fail("ASCII STL line " + nLines + ": a facet has " + vertices_in_facet + " vertices, not three");
                    in_facet = false;


                } else if (tokens[0].Equals("solid", StringComparison.OrdinalIgnoreCase)) {
                    STLSolid newObj = new STLSolid();
                    if (tokens.Length == 2)
                        newObj.Name = tokens[1];
                    else
                        newObj.Name = "object_" + Objects.Count;
                    Objects.Add(newObj);
                    in_solid = true;


                } else if (tokens[0].Equals("endsolid", StringComparison.OrdinalIgnoreCase)) {
                    // done object
                    if (in_facet && vertices_in_facet != 3)
                        return fail("ASCII STL line " + nLines + ": a facet has " + vertices_in_facet + " vertices, not three");
                    in_facet = false;
                    in_solid = false;
                    saw_endsolid = true;
                }
            }

            // a facet that the file ends in, a solid whose vertices do not make triangles, and a file that holds no facet and no endsolid
            // (cut off, or not an STL text file: eg a binary file) are errors, not a mesh of the complete part
            if (in_facet && vertices_in_facet != 3)
                return fail("ASCII STL ends inside a facet that has " + vertices_in_facet + " vertices (the file is truncated)");
            foreach (STLSolid solid in Objects)
                if (solid.Vertices.Count % 3 != 0)
                    return fail("ASCII STL solid " + solid.Name + " has " + solid.Vertices.Count + " vertices, which is not a multiple of three");
            if (nTokenLines > 0 && saw_endsolid == false && Objects.All(o => o.Vertices.Count == 0))
                return fail("ASCII STL has no facet and no endsolid (the file is truncated, or is not an STL text file)");

            foreach (STLSolid solid in Objects)
                BuildMesh(solid, builder);

            return new IOReadResult(IOCode.Ok, "");
        }






        protected virtual void BuildMesh(STLSolid solid, IMeshBuilder builder)
        {
            if (RebuildStrategy == Strategy.AutoBestResult) {
                DMesh3 result = BuildMesh_Auto(solid);
                builder.AppendNewMesh(result);

            } else if (RebuildStrategy == Strategy.IdenticalVertexWeld) {
                DMesh3 result = BuildMesh_IdenticalWeld(solid);
                builder.AppendNewMesh(result);
            } else if (RebuildStrategy == Strategy.TolerantVertexWeld) {
                DMesh3 result = BuildMesh_TolerantWeld(solid, WeldTolerance);
                builder.AppendNewMesh(result);
            } else {
                BuildMesh_NoMerge(solid, builder);
            }

            if (WantPerTriAttribs && solid.TriAttribs != null && builder.SupportsMetaData)
                builder.AppendMetaData(PerTriAttribMetadataName, solid.TriAttribs);
        }


        protected virtual void BuildMesh_NoMerge(STLSolid solid, IMeshBuilder builder)
        {
            /*int meshID = */builder.AppendNewMesh(false, false, false, false);

            DVectorArray3d dv = double_vertices(solid);
            if (dv != null) {
                int nTrisD = dv.Count / 3;
                for (int ti = 0; ti < nTrisD; ++ti) {
                    Vector3d va = dv[3 * ti], vb = dv[3 * ti + 1], vc = dv[3 * ti + 2];
                    int a = builder.AppendVertex(va.x, va.y, va.z);
                    int b = builder.AppendVertex(vb.x, vb.y, vb.z);
                    int c = builder.AppendVertex(vc.x, vc.y, vc.z);
                    builder.AppendTriangle(a, b, c);
                }
                return;
            }

            DVectorArray3f vertices = solid.Vertices;
            int nTris = vertices.Count / 3;
            for ( int ti = 0; ti < nTris; ++ti ) {
                Vector3f va = vertices[3 * ti];
                int a = builder.AppendVertex(va.x, va.y, va.z);
                Vector3f vb = vertices[3 * ti + 1];
                int b = builder.AppendVertex(vb.x, vb.y, vb.z);
                Vector3f vc = vertices[3 * ti + 2];
                int c = builder.AppendVertex(vc.x, vc.y, vc.z);

                builder.AppendTriangle(a, b, c);
            }
        }



        protected virtual DMesh3 BuildMesh_Auto(STLSolid solid)
        {
            DMesh3 fastWeldMesh = BuildMesh_IdenticalWeld(solid);
            int fastWeldMesh_bdryCount;
            if (check_for_cracks(fastWeldMesh, out fastWeldMesh_bdryCount, WeldTolerance)) {
                DMesh3 tolWeldMesh = BuildMesh_TolerantWeld(solid, WeldTolerance);
                int tolWeldMesh_bdryCount = count_boundary_edges(tolWeldMesh);

                if (tolWeldMesh_bdryCount < fastWeldMesh_bdryCount)
                    return tolWeldMesh;
                else
                    return fastWeldMesh;

            }

            return fastWeldMesh;
        }




        protected int count_boundary_edges(DMesh3 mesh) {
            int boundary_edge_count = 0;
            foreach (int eid in mesh.BoundaryEdgeIndices()) {
                boundary_edge_count++;
            }
            return boundary_edge_count;
        }



        protected bool check_for_cracks(DMesh3 mesh, out int boundary_edge_count, double crack_tol = MathUtil.ZeroTolerancef)
        {
            boundary_edge_count = 0;
            MeshVertexSelection boundary_verts = new MeshVertexSelection(mesh);
            foreach ( int eid in mesh.BoundaryEdgeIndices() ) {
                Index2i ev = mesh.GetEdgeV(eid);
                boundary_verts.Select(ev.a); boundary_verts.Select(ev.b);
                boundary_edge_count++;
            }
            if (boundary_verts.Count == 0)
                return false;
            

            AxisAlignedBox3d bounds = mesh.CachedBounds;
            PointHashGrid3d<int> borderV = new PointHashGrid3d<int>(bounds.MaxDim / 128, -1);
            foreach ( int vid in boundary_verts ) {
                Vector3d v = mesh.GetVertex(vid);
                var result = borderV.FindNearestInRadius(v, crack_tol, (existing_vid) => {
                    return v.Distance(mesh.GetVertex(existing_vid));
                });
                if (result.Key != -1)
                    return true;            // we found a crack vertex!
                borderV.InsertPoint(vid, v);
            }

            // found no cracks
            return false;
        }




        protected virtual DMesh3 BuildMesh_IdenticalWeld(STLSolid solid)
        {
            DMesh3Builder builder = new DMesh3Builder();
            builder.AppendNewMesh(false, false, false, false);

            DVectorArray3d dv = double_vertices(solid);
            if (dv != null) {
                int ND = dv.Count;
                int[] mapD = new int[ND];
                var uniqueD = new Dictionary<Vector3d, int>();
                for (int vi = 0; vi < ND; ++vi) {
                    Vector3d v = dv[vi];
                    int existing_idx;
                    if (uniqueD.TryGetValue(v, out existing_idx)) {
                        mapD[vi] = existing_idx;
                    } else {
                        int vid = builder.AppendVertex(v.x, v.y, v.z);
                        uniqueD[v] = vid;
                        mapD[vi] = vid;
                    }
                }
                append_mapped_triangles(solid, builder, mapD);
                return builder.Meshes[0];
            }

            DVectorArray3f vertices = solid.Vertices;
            int N = vertices.Count;
            int[] mapV = new int[N];

            Dictionary<Vector3f, int> uniqueV = new Dictionary<Vector3f, int>();
            for (int vi = 0; vi < N; ++vi) {
                Vector3f v = vertices[vi];
                int existing_idx;
                if (uniqueV.TryGetValue(v, out existing_idx)) {
                    mapV[vi] = existing_idx;
                } else {
                    int vid = builder.AppendVertex(v.x, v.y, v.z);
                    uniqueV[v] = vid;
                    mapV[vi] = vid;
                }
            }

            append_mapped_triangles(solid, builder, mapV);
            return builder.Meshes[0];
        }




        protected virtual DMesh3 BuildMesh_TolerantWeld(STLSolid solid, double weld_tolerance)
        {
            DMesh3Builder builder = new DMesh3Builder();
            builder.AppendNewMesh(false, false, false, false);

            DVectorArray3d dv = double_vertices(solid);
            if (dv != null) {
                int ND = dv.Count;
                int[] mapD = new int[ND];
                AxisAlignedBox3d boundsD = AxisAlignedBox3d.Empty;
                for (int i = 0; i < ND; ++i)
                    boundsD.Contain(dv[i]);
                int binsD = tolerant_weld_bins(ND);
                var uniqueD = new PointHashGrid3d<int>(boundsD.MaxDim / binsD, -1);
                Vector3d[] posD = new Vector3d[ND];
                for (int vi = 0; vi < ND; ++vi) {
                    Vector3d v = dv[vi];
                    var pair = uniqueD.FindNearestInRadius(v, weld_tolerance, (vid) => v.Distance(posD[vid]));
                    if (pair.Key == -1) {
                        int vid = builder.AppendVertex(v.x, v.y, v.z);
                        uniqueD.InsertPoint(vid, v);
                        mapD[vi] = vid;
                        posD[vid] = v;
                    } else {
                        mapD[vi] = pair.Key;
                    }
                }
                append_mapped_triangles(solid, builder, mapD);
                return builder.Meshes[0];
            }

            DVectorArray3f vertices = solid.Vertices;
            int N = vertices.Count;
            int[] mapV = new int[N];


            AxisAlignedBox3d bounds = AxisAlignedBox3d.Empty;
            for (int i = 0; i < N; ++i)
                bounds.Contain(vertices[i]);

            // [RMS] because we are only searching within tiny radius, there is really no downside to
            // using lots of bins here, except memory usage. If we don't, and the mesh has a ton of triangles
            // very close together (happens all the time on big meshes!), then this step can start
            // to take an *extremely* long time!
            int num_bins = 256;
            if (N > 100000)   num_bins = 512;
            if (N > 1000000)  num_bins = 1024;
            if (N > 2000000) num_bins = 2048;
            if (N > 5000000) num_bins = 4096;

            PointHashGrid3d<int> uniqueV = new PointHashGrid3d<int>(bounds.MaxDim / (float)num_bins, -1);
            Vector3f[] pos = new Vector3f[N];
            for (int vi = 0; vi < N; ++vi) {
                Vector3f v = vertices[vi];

                var pair = uniqueV.FindNearestInRadius(v, weld_tolerance, (vid) => {
                    return v.Distance(pos[vid]);
                });
                if (pair.Key == -1) {
                    int vid = builder.AppendVertex(v.x, v.y, v.z);
                    uniqueV.InsertPoint(vid, v);
                    mapV[vi] = vid;
                    pos[vid] = v;
                } else {
                    mapV[vi] = pair.Key;
                }
            }

            append_mapped_triangles(solid, builder, mapV);
            return builder.Meshes[0];
        }



        // the bins of the tolerant weld's hash grid, as in BuildMesh_TolerantWeld
        static int tolerant_weld_bins(int N)
        {
            int num_bins = 256;
            if (N > 100000) num_bins = 512;
            if (N > 1000000) num_bins = 1024;
            if (N > 2000000) num_bins = 2048;
            if (N > 5000000) num_bins = 4096;
            return num_bins;
        }

        void append_mapped_triangles(STLSolid solid, DMesh3Builder builder, int[] mapV)
        {
            int nTris = solid.Vertices.Count / 3;
            for (int ti = 0; ti < nTris; ++ti) {
                int a = mapV[3 * ti];
                int b = mapV[3 * ti + 1];
                int c = mapV[3 * ti + 2];
                if (a == b || a == c || b == c)     // don't try to add degenerate triangles
                    continue;
                builder.AppendTriangle(a, b, c);
            }
        }





        // a damaged file: the warning and the error result
        IOReadResult fail(string sMessage)
        {
            emit_warning(sMessage);
            return new IOReadResult(IOCode.FileParsingError, sMessage);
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
