using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace G3Demos.Demos
{
    /// <summary>
    /// Runs one demo case from JSON parameters and returns a one-line summary: the same code path as the UI, callable
    /// from the browser check (e2e/smoke.mjs, through JS interop) and from a native console host, so that WebAssembly
    /// and native results can be compared line by line (e2e/cases.json).
    /// </summary>
    public static class Probe
    {
        static readonly JsonSerializerOptions options = new JsonSerializerOptions {
            IncludeFields = true, PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() }
        };

        public static string RunCase(string demo, string json)
        {
            CultureInfo prev = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            DemoResult r;
            try {
                switch (demo) {
                    case "boolean": r = BooleanDemo.Compute(JsonSerializer.Deserialize<BooleanParams>(json, options)); break;
                    case "repair": r = RepairDemo.Compute(JsonSerializer.Deserialize<RepairParams>(json, options)); break;
                    case "remesh": r = RemeshDemo.Compute(JsonSerializer.Deserialize<RemeshParams>(json, options)); break;
                    case "wrap": r = WrapDemo.Compute(JsonSerializer.Deserialize<WrapParams>(json, options)); break;
                    case "contour": r = ContourDemo.Compute(JsonSerializer.Deserialize<ContourParams>(json, options)); break;
                    case "quad": r = QuadDemo.Compute(JsonSerializer.Deserialize<QuadParams>(json, options)); break;
                    case "geodesic": r = GeodesicDemo.Compute(JsonSerializer.Deserialize<GeodesicParams>(json, options)); break;
                    case "tet": r = TetDemo.Compute(JsonSerializer.Deserialize<TetParams>(json, options)); break;
                    case "analysis": r = AnalysisDemo.Compute(JsonSerializer.Deserialize<AnalysisParams>(json, options)); break;
                    case "uv": r = UvDemo.Compute(JsonSerializer.Deserialize<UvParams>(json, options)); break;
                    case "mesh2d": r = Mesh2dDemo.Compute(JsonSerializer.Deserialize<Mesh2dParams>(json, options)); break;
                    case "terrain": r = TerrainDemo.Compute(JsonSerializer.Deserialize<TerrainParams>(json, options)); break;
                    case "deform": r = DeformDemo.Compute(JsonSerializer.Deserialize<DeformParams>(json, options)); break;
                    case "tolerance-band": r = ToleranceBandDemo.Compute(JsonSerializer.Deserialize<ToleranceBandParams>(json, options)); break;
                    case "terrain-offset": r = TerrainOffsetDemo.Compute(JsonSerializer.Deserialize<TerrainOffsetParams>(json, options)); break;
                    case "certified-remesh": r = CertifiedRemeshDemo.Compute(JsonSerializer.Deserialize<CertifiedRemeshParams>(json, options)); break;
                    default: return "unknown demo " + demo;
                }
            } catch (Exception e) {
                return "EXCEPTION " + e.GetType().Name + ": " + e.Message;
            } finally {
                CultureInfo.CurrentCulture = prev;
            }
            var sb = new StringBuilder();
            sb.Append(r.HeadlineState).Append(" | ").Append(r.Headline).Append(" | input=").Append(r.InputHash).Append(" | output=").Append(r.OutputHash);
            foreach (StatusGroup g in r.Groups)
                foreach (StatusRow row in g.Rows)
                    if (row.State == RowState.Bad || row.State == RowState.Warn || row.Name.StartsWith("V(") || row.Name == "ResultPath"
                        || row.Name == "triangles / vertices" || row.Name == "volume / area" || row.Name == "Status"
                        || row.Name.StartsWith("shells") || row.Name.StartsWith("min distance") || row.Name.StartsWith("pin")
                        || row.Name.StartsWith("VolumeFraction") || row.Name.StartsWith("measured") || row.Name.StartsWith("BandCertified")
                        || row.Name.StartsWith("EstimatedTriangles") || row.Name == "quad share" || row.Name == "min dihedral angle"
                        || row.Name == "NotValidReason" || row.Name == "packing coverage")
                        sb.Append(" | ").Append(g.Title.Split(' ')[0]).Append('.').Append(row.Name).Append('=').Append(row.Value);
            return sb.ToString();
        }
    }
}
