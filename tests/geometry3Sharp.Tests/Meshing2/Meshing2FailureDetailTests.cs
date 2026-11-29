using Meshing2Acceptance;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> a Failed run of a 2D mesher candidate carries the mesher's own text (Mesh2Output.FailureDetail), which MeshFuzzPilot
    /// appends to the kind of a Failed finding; a report, no rule. QualityMesh2Candidate builds its output with the constrained
    /// Delaunay candidate's Output(), so one place sets the text for both </summary>
    public class Meshing2FailureDetailTests
    {
        // two constraints that cross at (1, 1), with crossings not resolved: a Failed run (CrossingConstraints) of procedural size
        static Mesh2Input Cross()
        {
            var input = new Mesh2Input {
                X = new[] { 0.0, 2.0, 0.0, 2.0 }, Y = new[] { 0.0, 2.0, 2.0, 0.0 }, ResolveCrossings = false
            };
            input.Segments.Add(new SegmentInput(0, 1));
            input.Segments.Add(new SegmentInput(2, 3));
            return input;
        }

        [Fact]
        public void ConstrainedDelaunayCandidate_FailedRunCarriesTheMesherText()
        {
            Mesh2Output o = new ConstrainedDelaunayMesh2Candidate().Run(Cross());
            Assert.Equal(Mesh2Status.Failed, o.Status);
            Assert.Equal("CrossingConstraints", o.FailureKind);
            Assert.Contains("ResolveCrossings is off", o.FailureDetail);
        }

        [Fact]
        public void QualityCandidate_FailedRunCarriesTheMesherText()
        {
            // (the candidate that MeshFuzzPilot's Targets2 reads)
            Mesh2Output o = new QualityMesh2Candidate().Run(Cross());
            Assert.Equal(Mesh2Status.Failed, o.Status);
            Assert.Equal("CrossingConstraints", o.FailureKind);
            Assert.Contains("ResolveCrossings is off", o.FailureDetail);
        }

        [Fact]
        public void SuccessfulRun_HasNoFailureDetail()
        {
            var input = Cross();
            input.ResolveCrossings = true;
            Mesh2Output o = new QualityMesh2Candidate().Run(input);
            Assert.Equal(Mesh2Status.Success, o.Status);
            Assert.Null(o.FailureDetail);
        }
    }
}
