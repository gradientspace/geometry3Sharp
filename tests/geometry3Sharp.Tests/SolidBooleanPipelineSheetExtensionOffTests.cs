using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using g3;
using gs;
using geometry3Sharp.Tests.SheetExt;
using Xunit;
using Roles = System.Collections.Generic.List<g3.ExactMeshBoolean.InputRole>;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// SolidBooleanPipeline.SheetExtension = Off (the default) is the run without the option, bit for bit: the status, the error text, the route, the report's numbers
    /// and the result mesh of several fixtures (a cut, a flush rim cured by the grid retry, short sheets that are refused, stated and routed, with and without the
    /// repair fallback, two short sheets, a sheet that cuts) are hashed, and the hashes are those of the library with the option off (taken with this file on
    /// the base library: the file does not use the option, so it compiles there). A mode that is ignored (always on) changes the fixtures with a short sheet.
    /// </summary>
    public class SolidBooleanPipelineSheetExtensionOffTests
    {
        const ExactMeshBoolean.Operations D = ExactMeshBoolean.Operations.Difference;
        static readonly double[] Ys = { -2.3, -0.5, 1.3, 3.1, 4.9, 6.7, 8.5, 10.3, 12.1 };
        static readonly ExactMeshBoolean.InputRole S = ExactMeshBoolean.InputRole.Sheet, Sol = ExactMeshBoolean.InputRole.Solid;

        static DMesh3 Cube() => SheetGeometry.Box(0, 0, 0, 10, 10, 10);

        static DMesh3 Bent(double xe, double z0, bool up) =>
            SheetGeometry.Grid(new[] { -2.3, 1.1, 5.0, (5.0 + xe) / 2, xe }, Ys, (x, y) => z0 + 0.3 * Math.Max(0, x - 5), up);

        static DMesh3 Short(double share, double z0 = 5, bool up = true)
        {
            double xe = 10 - share * 18;
            for (int i = 0; i < 8; ++i)
                xe = 10 - share * Bent(xe, z0, up).GetBounds().Diagonal.Length;
            return Bent(xe, z0, up);
        }

        const double T = 1.2e6;

        static DMesh3 FlushCutter()
        {
            var m = new DMesh3();
            Vector2d[] poly = { new Vector2d(3, 3), new Vector2d(7, 3), new Vector2d(7, 7), new Vector2d(3, 7) };
            var low = new int[4]; var rim = new int[4];
            for (int i = 0; i < 4; ++i) {
                low[i] = m.AppendVertex(new Vector3d(T + poly[i].x, T + poly[i].y, T + 2));
                double top = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(T + 5) - (1 + i % 3));
                rim[i] = m.AppendVertex(new Vector3d(T + poly[i].x, T + poly[i].y, top));
            }
            for (int i = 0; i < 4; ++i) {
                int j = (i + 1) % 4;
                m.AppendTriangle(low[i], low[j], rim[j]);
                m.AppendTriangle(low[i], rim[j], rim[i]);
            }
            m.AppendTriangle(low[0], low[2], low[1]);
            m.AppendTriangle(low[0], low[3], low[2]);
            return m;
        }

        public static readonly string[] Names = {
            "closed tool", "flush rim", "stated short sheet", "routed short sheet", "routed short sheet with repair", "two stated short sheets", "sheet that cuts", "stated deep sheet"
        };

        public static IEnumerable<object[]> Fixtures() => Names.Select(n => new object[] { n });

        static SolidBooleanPipeline Make(string name)
        {
            Func<List<DMesh3>, SolidBooleanPipeline> p = m => new SolidBooleanPipeline(m, D);
            switch (name) {
                case "closed tool": return p(new List<DMesh3> { Cube(), SheetGeometry.Box(3, 3, 3, 12, 7, 7) });
                case "flush rim": return p(new List<DMesh3> { SheetGeometry.Box(T, T, T, T + 10, T + 10, T + 5), FlushCutter() });
                case "stated short sheet": { var q = p(new List<DMesh3> { Cube(), Short(0.005) }); q.InputRoles = new Roles { Sol, S }; return q; }
                case "routed short sheet": return p(new List<DMesh3> { Cube(), Short(0.005) });
                case "routed short sheet with repair": { var q = p(new List<DMesh3> { Cube(), Short(0.005) }); q.InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepair; return q; }
                case "two stated short sheets": { var q = p(new List<DMesh3> { Cube(), Short(0.005, 3, true), Short(0.005, 7, false) }); q.InputRoles = new Roles { Sol, S, S }; return q; }
                case "sheet that cuts": return p(new List<DMesh3> { Cube(), SheetGeometry.Grid(new[] { -2.3, 5.0, 12.1 }, Ys, (x, y) => 3 + 0.3 * Math.Max(0, x - 5), true) });
                default: { var q = p(new List<DMesh3> { Cube(), Short(0.08) }); q.InputRoles = new Roles { Sol, S }; return q; }
            }
        }

        // Every number in a text is replaced by the bits of the double it parses to: .NET Framework writes "R" with 17 digits where .NET Core writes the shortest 16, the doubles are the same
        static string Canon(string s)
        {
            return System.Text.RegularExpressions.Regex.Replace(s, @"-?[0-9]+(\.[0-9]+)?([eE][+-]?[0-9]+)?", m => {
                double d;
                return double.TryParse(m.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? "#" + BitConverter.DoubleToInt64Bits(d).ToString("x16") : m.Value;
            });
        }

        // FNV-1a over what a run returns that does not depend on the clock: the status, the error text, the route steps (name, input, reason, change, sheet reason, grid), every public
        // field of the report except the times, the route and the extension's own list (by name, so that the file does not use the option and compiles on the library before it), and the mesh
        static string Hash(SolidBooleanPipeline p)
        {
            ulong h = 14695981039346656037UL;
            Action<byte[]> add = bytes => { foreach (byte b in bytes) { h ^= b; h *= 1099511628211UL; } };
            Action<string> str = s => add(Encoding.UTF8.GetBytes(s == null ? "<null>" : Canon(s)));
            Action<double> dbl = d => add(BitConverter.GetBytes(d));
            Action<long> lng = l => add(BitConverter.GetBytes(l));
            str(p.Status.ToString()); str(p.BooleanStatus.ToString()); str(p.SheetReason.ToString()); str(p.Error);
            foreach (SolidBooleanRouteStep s in p.Report.Route) {
                str(s.Name); lng(s.Input); str(s.Reason); str(s.Change); str(s.SheetReason.ToString()); dbl(s.Grid);
            }
            foreach (System.Reflection.FieldInfo f in typeof(SolidBooleanReport).GetFields().OrderBy(x => x.Name, StringComparer.Ordinal)) {
                if (f.Name.EndsWith("Milliseconds") || f.Name == "Route" || f.Name == "SheetExtensions")
                    continue;
                str(f.Name); str(Flat(f.GetValue(p.Report)));
            }
            if (p.Result != null) {
                lng(p.Result.VertexCount); lng(p.Result.TriangleCount);
                foreach (int v in p.Result.VertexIndices()) { Vector3d x = p.Result.GetVertex(v); dbl(x.x); dbl(x.y); dbl(x.z); }
                foreach (int t in p.Result.TriangleIndices()) { Index3i x = p.Result.GetTriangle(t); lng(x.a); lng(x.b); lng(x.c); }
            }
            return h.ToString("x16");
        }

        static string Flat(object v)
        {
            if (v == null) return "null";
            if (v is double dv) return dv.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            if (v is float fv) return fv.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            if (v is string || v.GetType().IsPrimitive || v.GetType().IsEnum) return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
            if (v is System.Collections.IDictionary dict) {
                var pairs = new List<string>();
                foreach (System.Collections.DictionaryEntry de in dict)
                    pairs.Add(Flat(de.Key) + "=" + Flat(de.Value));
                pairs.Sort(StringComparer.Ordinal);
                return "{" + string.Join(";", pairs) + "}";
            }
            if (v is System.Collections.IEnumerable e) return "[" + string.Join(";", e.Cast<object>().Select(Flat)) + "]";
            return string.Join(",", v.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(f => !f.Name.EndsWith("Milliseconds"))
                .OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => f.Name + "=" + Flat(f.GetValue(v))));
        }

        // recaptured after adding SolidBooleanReport.InputDiagnostics and Remediations (Stage 5A/5B; SheetExtension = Off stays bit-identical). Outcomes: a cut (closed tool, flush rim by the grid retry, sheet that cuts), the
        // refusal BooleanFailed / SheetRefused (stated short sheet, two of them, stated deep sheet: distinct rim witness points in Report.Remediations),
        // and OpenInput after the fallback (routed short sheet, with and without the repair)
        static readonly Dictionary<string, string> Expected = new Dictionary<string, string> {
            { "closed tool", "e104354454fd2295" },
            { "flush rim", "f7eaf2da92bfbfd7" },
            { "stated short sheet", "ae1322af1a60715c" },
            { "routed short sheet", "772c46d802b562e4" },
            { "routed short sheet with repair", "6b5c98e3d095725c" },
            { "two stated short sheets", "99fb4035f17cb23f" },
            { "sheet that cuts", "23df028512e4fe85" },
            { "stated deep sheet", "efafd472b7c40ea0" },
        };

        [Theory]
        [MemberData(nameof(Fixtures))]
        public void TheDefault_IsTheRunOfTheLibraryBeforeTheOption_BitForBit(string name)
        {
            SolidBooleanPipeline p = Make(name);
            p.Compute();
            string h = Hash(p);
            Assert.True(Expected[name] == h, name + " => " + h);
        }
    }
}
