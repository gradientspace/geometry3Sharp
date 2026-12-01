using System;
using System.Collections.Generic;
using System.IO;
using g3;
using g3.Clipper2;
using Xunit;
using static geometry3Sharp.Clipper2.Tests.Oracle;

namespace geometry3Sharp.Clipper2.Tests
{
    /// <summary>
    /// The claims of docs/guides/meshing-2d-and-tet.md about the Clipper2 add-on that the contract audit (#1786 section 3) found without
    /// a test; the others are mapped in docs/qa/guide-claims.md.
    /// </summary>
    public class GuideClipper2ClaimsTests
    {
        static string GuidePath()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent) {
                string f = Path.Combine(dir.FullName, "docs", "guides", "meshing-2d-and-tet.md");
                if (File.Exists(f)) return f;
            }
            throw new FileNotFoundException("docs/guides/meshing-2d-and-tet.md above " + AppContext.BaseDirectory);
        }

        // Guide claim: meshing-2d-and-tet#clipper2 (the guide's snippet compiles and runs, verbatim but for the inputs it needs; its lines
        // must be in the guide, so a change of the snippet fails here until the copy follows it)
        [Fact]
        public void Guide_Clipper2Snippet_CompilesAndRuns()
        {
            string guide = File.ReadAllText(GuidePath());
            foreach (string line in new[] {
                "Clipper2Result merged = Clipper2Polygons.Union(footprints);",
                "Clipper2Result zone = Clipper2Polygons.Offset(merged.Polygons, 3.0,",
                "new Clipper2Options { JoinType = JoinType.Miter, MiterLimit = 2 });",
                "Clipper2Result free = Clipper2Polygons.Difference(new[] { parcel }, zone.Polygons);",
                "if (!free.Ok)",
                "Console.WriteLine($\"{free.Status}: {free.Error}\");" })
                Assert.Contains(line, guide);

            var footprints = new List<GeneralPolygon2d> { Rect(10, 10, 30, 25), Rect(25, 15, 40, 30) };
            GeneralPolygon2d parcel = Rect(0, 0, 100, 60);
            Clipper2Result merged = Clipper2Polygons.Union(footprints);
            Clipper2Result zone = Clipper2Polygons.Offset(merged.Polygons, 3.0,
                new Clipper2Options { JoinType = JoinType.Miter, MiterLimit = 2 });
            Clipper2Result free = Clipper2Polygons.Difference(new[] { parcel }, zone.Polygons);
            if (!free.Ok)
                Console.WriteLine($"{free.Status}: {free.Error}");
            Assert.True(free.Ok);
            Assert.Single(free.Polygons);
            Assert.Single(free.Polygons[0].Holes);
            Assert.True(Math.Abs(Area(free.Polygons) - (6000 - 811)) < 1e-6);
        }

        // Guide claim: meshing-2d-and-tet#clipper2 (PrecisionBits default 40; the statuses Success, InvalidInput, InvalidParameter, Failed;
        // FillRule NonZero by default; JoinType Round / Miter / Square / Bevel, EndType Round / Butt / Square / Joined)
        [Fact]
        public void Guide_Clipper2_DefaultsAndEnums()
        {
            var o = new Clipper2Options();
            Assert.Equal(40, o.PrecisionBits);
            Assert.Equal(FillRule.NonZero, o.FillRule);
            Assert.Null(o.Frame);
            Assert.Equal(new[] { "Success", "InvalidInput", "InvalidParameter", "Failed" }, Enum.GetNames(typeof(Clipper2Status)));
            foreach (string j in new[] { "Round", "Miter", "Square", "Bevel" }) Assert.True(Enum.IsDefined(typeof(JoinType), j), j);
            foreach (string e in new[] { "Round", "Butt", "Square", "Joined" }) Assert.True(Enum.IsDefined(typeof(EndType), e), e);
        }
    }
}
