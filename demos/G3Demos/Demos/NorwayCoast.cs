using System.Security.Cryptography;
using g3;

namespace G3Demos.Demos
{
    /// <summary>Fetches a verified Natural Earth 1:10m land outline for the 2D meshing demo.</summary>
    internal static class NorwayCoast
    {
        // The CORS-enabled versioned copy is byte-identical to ne_10m_land.shp from the Natural Earth 5.1.1 archive.
        const string Url = "https://raw.githubusercontent.com/nvkelso/natural-earth-vector/v5.1.1/10m_physical/ne_10m_land.shp";
        const string Sha256 = "4cad3a49bc75c1a4c2f3d7efae04f2f8e63151c96764b2658effabf524331fa6";
        static Vector2d[] cached;

        public static async Task LoadAsync()
        {
            if (cached != null) return;
            using var client = new HttpClient();
            byte[] data;
            try { data = await client.GetByteArrayAsync(Url); }
            catch (HttpRequestException e) {
                throw new HttpRequestException($"Could not download Natural Earth 5.1.1 land data from {Url}: {e.Message}", e);
            }
            string hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if (hash != Sha256)
                throw new InvalidDataException($"Natural Earth land data checksum does not match version 5.1.1 (expected {Sha256}, got {hash}).");
            cached = ExtractOutline(data);
        }

        // The .shp contains polygon records. Identify the island by its point count and geographic bounds.
        static Vector2d[] ExtractOutline(byte[] data)
        {
            using var stream = new MemoryStream(data, writable: false);
            using var reader = new BinaryReader(stream);
            stream.Position = 100;
            while (stream.Position < stream.Length) {
                reader.ReadInt32(); // big-endian record number, not needed
                byte[] length = reader.ReadBytes(4);
                if (length.Length != 4) throw new InvalidDataException("Incomplete shapefile record.");
                int words = (length[0] << 24) | (length[1] << 16) | (length[2] << 8) | length[3];
                long end = stream.Position + 2L * words;
                if (end > stream.Length || end < stream.Position) throw new InvalidDataException("Invalid shapefile record length.");
                if (reader.ReadInt32() == 5) {
                    stream.Position += 32; // record bounding box
                    int partCount = reader.ReadInt32(), pointCount = reader.ReadInt32();
                    if (partCount < 0 || pointCount < 0 || stream.Position + 4L * partCount + 16L * pointCount > end)
                        throw new InvalidDataException("Invalid polygon record.");
                    var starts = new int[partCount + 1];
                    for (int i = 0; i < partCount; ++i) starts[i] = reader.ReadInt32();
                    starts[partCount] = pointCount;
                    long points = stream.Position;
                    for (int part = 0; part < partCount; ++part) {
                        int first = starts[part], last = starts[part + 1];
                        if (first < 0 || last < first || last > pointCount) throw new InvalidDataException("Invalid polygon parts.");
                        if (last - first != 361) continue;
                        stream.Position = points + 16L * first;
                        var candidate = new Vector2d[360];
                        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
                        for (int i = 0; i < 361; ++i) {
                            double x = reader.ReadDouble(), y = reader.ReadDouble();
                            minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                            if (i < candidate.Length) {
                                // Match the nine-decimal source excerpt, then project about 68.6 degrees north.
                                x = Math.Round(x, 9); y = Math.Round(y, 9);
                                candidate[i] = new Vector2d((x - 15.78) * 0.9125, (y - 68.6) * 2.5);
                            }
                        }
                        if (Math.Abs(minX - 14.986827019) < 1e-8 && Math.Abs(minY - 68.253322658) < 1e-8)
                            return candidate;
                    }
                }
                stream.Position = end;
            }
            throw new InvalidDataException("The Norwegian island outline was not found in the verified data.");
        }

        public static Vector2d[] Outline() => cached ?? throw new InvalidOperationException("The coastline has not been loaded.");
    }
}
