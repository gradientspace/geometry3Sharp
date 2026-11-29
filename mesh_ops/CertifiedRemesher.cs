// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;

namespace g3
{
    /// <summary>
    /// Certified surface remeshing by restricted Delaunay refinement (docs/guides/remeshing-and-deformation.md,
    /// docs/design/CERTIFIED_REMESHING.md sections 4, 14.8 and 14.9). The input must be a clean closed mesh
    /// (MeshRobustRepair.NotCleanReason empty, self-intersections included); its vertices are not kept: the result is a
    /// new mesh of sample points on the input surface.
    ///
    /// Status Certified means every check of the certificate held, decided with exact predicates on the final
    /// samples: the result is then homeomorphic to the input, every point of it is within MaxBallRadius of the input and
    /// every point of the input within MaxBallRadius of it, and the result is closed, manifold, oriented like the input
    /// and has finite coordinates. RadiusEdgeBound (circumradius / shortest edge of each triangle) is a refinement goal,
    /// not part of the certificate: a triangle whose fix would need a sample closer than MinSeparation stays as it is.
    /// Uncertified: the refinement stopped with violations left (Violations counts them; typical for sharp creases below
    /// about 45 degrees, which the method does not handle); the result is not guaranteed to be a valid surface.
    /// InvalidInput: the input or a setting is refused (Result null). LimitReached: MaxSamples samples were used.
    ///
    /// Deterministic: the same input and settings give the same result bits, and scaling the input and the lengths by
    /// a power of two scales the result exactly. Single-threaded.
    /// </summary>
    public sealed class CertifiedRemesher
    {
        /// <summary> the outcome of Compute </summary>
        public enum ResultStatus
        {
            /// <summary> Compute has not run </summary>
            NotComputed,
            /// <summary> every check of the certificate held (see the class comment) </summary>
            Certified,
            /// <summary> the refinement stopped with violations left (Violations) </summary>
            Uncertified,
            /// <summary> the input is not a clean closed mesh with finite coordinates, or a setting is out of range </summary>
            InvalidInput,
            /// <summary> MaxSamples samples were used before the refinement finished </summary>
            LimitReached
        }

        /// <summary> the violations of the certificate left at the end (all 0 when Certified) </summary>
        public struct ViolationCounts
        {
            /// <summary> Voronoi edges that meet the surface more than once </summary>
            public int EdgeClause;
            /// <summary> Voronoi facets that meet the surface in something other than one arc </summary>
            public int ArcClause;
            /// <summary> Voronoi cells that meet the surface in something other than one disk </summary>
            public int CellClause;
            /// <summary> cells of the bounding-box corners that still meet the surface (too few samples there) </summary>
            public int CornerClause;
            /// <summary> surface Delaunay balls and cells with a point farther than MaxBallRadius from their sample </summary>
            public int FarClause;

            /// <summary> the sum of all counts </summary>
            public int Total => EdgeClause + ArcClause + CellClause + CornerClause + FarClause;
        }

        /// <summary> the largest radius of a surface Delaunay ball, which is also the distance bound of the result both
        /// ways (required, &gt; 0, in the units of the input) </summary>
        public double MaxBallRadius;
        /// <summary> the goal for circumradius / shortest edge of the result's triangles (default 1: angles of at least 30
        /// degrees); &gt; 0 </summary>
        public double RadiusEdgeBound = 1;
        /// <summary> no sample is inserted closer than this to another one (0: MaxBallRadius / 16); at least 2^-100 of the
        /// input's extent </summary>
        public double MinSeparation;
        /// <summary> the largest number of samples, the 8 corners of the internal bounding box included (more than 8; at
        /// most 2^21 are used) </summary>
        public int MaxSamples = 1 << 20;

        /// <summary> the outcome of the last Compute </summary>
        public ResultStatus Status { get; private set; }
        /// <summary> the result of the last Compute (null for NotComputed and InvalidInput) </summary>
        public DMesh3 Result { get; private set; }
        /// <summary> the violations left by the last Compute </summary>
        public ViolationCounts Violations { get; private set; }

        /// <summary> remeshes input (which is not modified); sets Status, Result and Violations </summary>
        public void Compute(DMesh3 input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            var rdr = new RestrictedDelaunayRefinement {
                RMax = MaxBallRadius,
                Rho = RadiusEdgeBound,
                HMin = MinSeparation,
                MaxSamples = MaxSamples
            };
            rdr.Compute(input);
            Status = map(rdr.Status);
            Result = Status == ResultStatus.InvalidInput ? null : rdr.Output;
            Violations = new ViolationCounts {
                EdgeClause = rdr.BadEdges,
                ArcClause = rdr.BadArcs,
                CellClause = rdr.BadCells,
                CornerClause = rdr.CornerCells,
                FarClause = rdr.FarBalls + rdr.FarCells
            };
        }

        static ResultStatus map(RestrictedDelaunayRefinement.ResultStatus s)
        {
            switch (s) {
                case RestrictedDelaunayRefinement.ResultStatus.Certified: return ResultStatus.Certified;
                case RestrictedDelaunayRefinement.ResultStatus.Uncertified: return ResultStatus.Uncertified;
                case RestrictedDelaunayRefinement.ResultStatus.LimitReached: return ResultStatus.LimitReached;
                case RestrictedDelaunayRefinement.ResultStatus.InvalidInput: return ResultStatus.InvalidInput;
                default: return ResultStatus.NotComputed;
            }
        }
    }
}
