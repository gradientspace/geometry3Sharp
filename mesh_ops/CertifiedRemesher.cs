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
    /// not part of the certificate: Certified does not guarantee it on every triangle, since a triangle whose split would
    /// need a sample closer than MinSeparation stays as it is.
    /// Uncertified: the refinement stopped with violations left (Violations counts them; typical for sharp creases below
    /// about 45 degrees, which the method does not handle), or, with Violations.Total 0, the result is too close to the
    /// subnormal range to be claimed (a nonzero result coordinate below 2^-970 in magnitude, or one that the internal
    /// power-of-two scaling cannot give back exactly); Result is then not
    /// guaranteed to be a valid surface. LimitReached: MaxSamples samples were used; Result is the partial mesh, with no
    /// guarantee either. InvalidInput: the input or a setting is refused (Result null).
    ///
    /// Deterministic: the same input and settings give the same result bits, and scaling the input and the lengths by
    /// a power of two scales the result exactly (as long as no nonzero result coordinate falls below 2^-970).
    /// Single-threaded. The input is scaled internally by the power of two 2^e of its largest absolute coordinate; the
    /// limits of the settings below are relative to that.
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
        /// ways (required, &gt; 0, in the units of the input; at most about 2^509 times 2^e) </summary>
        public double MaxBallRadius;
        /// <summary> the goal for circumradius / shortest edge of the result's triangles (default 1: angles of at least 30
        /// degrees); between about 1.5e-154 and 1.3e154 (its square finite and normal) </summary>
        public double RadiusEdgeBound = 1;
        /// <summary> no sample is inserted closer than this to another one (0: MaxBallRadius / 16); at least 2^-100 times
        /// 2^e (the power of two of the largest absolute coordinate, not the extent: a mesh far from the origin needs a
        /// larger value) </summary>
        public double MinSeparation;
        /// <summary> the largest number of samples, the 8 corners of the internal bounding box included (more than 8; at
        /// most 2^21 are used) </summary>
        public int MaxSamples = 1 << 20;

        /// <summary> the outcome of the last Compute </summary>
        public ResultStatus Status { get; private set; }
        /// <summary> the result of the last Compute (null for NotComputed and InvalidInput; guaranteed only for Certified) </summary>
        public DMesh3 Result { get; private set; }
        /// <summary> the violations left by the last Compute </summary>
        public ViolationCounts Violations { get; private set; }
        /// <summary>
        /// the cause of InvalidInput (null otherwise): the first setting out of range, an empty mesh, a non-finite coordinate, the
        /// defect of an unclean mesh (MeshRobustRepair.NotCleanReason), or a value that the scaling by the power of two of the largest
        /// coordinate cannot keep (eg a MinSeparation below 2^-100 of it, at coordinates far from the origin)
        /// </summary>
        public string Error { get; private set; }

        /// <summary> remeshes input (which is not modified); sets Status, Result and Violations (reset first, so an
        /// exception leaves NotComputed) </summary>
        public void Compute(DMesh3 input)
        {
            Status = ResultStatus.NotComputed; Result = null; Violations = default; Error = null;
            if (input == null) throw new ArgumentNullException(nameof(input));
            var rdr = new RestrictedDelaunayRefinement {
                RMax = MaxBallRadius,
                Rho = RadiusEdgeBound,
                HMin = MinSeparation,
                MaxSamples = MaxSamples
            };
            rdr.Compute(input);
            Status = map(rdr.Status);
            Result = rdr.Output;   // (null for InvalidInput)
            Violations = new ViolationCounts {
                EdgeClause = rdr.BadEdges,
                ArcClause = rdr.BadArcs,
                CellClause = rdr.BadCells,
                CornerClause = rdr.CornerCells,
                FarClause = rdr.FarBalls + rdr.FarCells
            };
            if (Status == ResultStatus.InvalidInput)
                Error = InvalidReason(input);
        }

        // the cause of an InvalidInput, for Error: the checks of the refinement's gate in its order (a description only, the decision is
        // the refinement's; InvalidInput had no reason, #1786)
        string InvalidReason(DMesh3 input)
        {
            if (!(MaxBallRadius > 0) || double.IsInfinity(MaxBallRadius)) return "MaxBallRadius must be positive and finite";
            if (!(RadiusEdgeBound > 0) || !(RadiusEdgeBound * RadiusEdgeBound <= double.MaxValue) || !(RadiusEdgeBound * RadiusEdgeBound >= 2.2250738585072014e-308))
                return "RadiusEdgeBound must be positive with a finite, normal square";
            if (!(MinSeparation >= 0) || double.IsInfinity(MinSeparation)) return "MinSeparation must be finite and not negative";
            if (MaxSamples <= 8) return "MaxSamples must be more than 8";
            if (input.TriangleCount == 0) return "the mesh has no triangles";
            foreach (int v in input.VertexIndices())
                if (!input.GetVertex(v).IsFinite) return "vertex " + v + " is not finite";
            string unclean = gs.MeshRobustRepair.NotCleanReason(input, true);
            if (unclean != "") return "the mesh is not clean: " + unclean;
            return "a coordinate, MaxBallRadius or MinSeparation does not survive the scaling by the power of two of the largest coordinate"
                + " (MinSeparation, or MaxBallRadius / 16, must be at least 2^-100 of it; coordinates below 2^1020)";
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
