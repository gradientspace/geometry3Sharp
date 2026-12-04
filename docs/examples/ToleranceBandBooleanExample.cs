using g3;

namespace g3.Examples
{
    /// <summary>
    /// Certified 3-valued tolerance-band (interval-solid) boolean evaluation using <see cref="ToleranceBandBoolean"/>,
    /// computing rounded boundaries for the exact <c>Certain</c>, <c>UncertainBand</c>, and <c>Possible</c> regions
    /// together with outward-rounded exact unrounded volume enclosures in a single exact arrangement partition.
    /// </summary>
    public static class ToleranceBandBooleanExample
    {
        static DMesh3 Box(double x0, double x1, double y0, double y1, double z0, double z1)
        {
            return new TrivialBox3Generator() {
                Box = new Box3d(
                    new Vector3d(0.5 * (x0 + x1), 0.5 * (y0 + y1), 0.5 * (z0 + z1)),
                    new Vector3d(0.5 * (x1 - x0), 0.5 * (y1 - y0), 0.5 * (z1 - z0)))
            }.Generate().MakeDMesh();
        }

        /// <summary>
        /// Evaluates a non-monotone expression <c>(A \ B) U (B ∩ C)</c> over explicit caller-supplied box envelopes
        /// under pointwise <see cref="ToleranceEvaluationMode.Supervaluation"/> (eliminating interval dependency on
        /// the repeated operand <c>B</c>).
        /// </summary>
        public static ToleranceBandBoolean EvaluateWithExplicitEnvelopes(double tau = 0.1)
        {
            var sA = new ToleranceSolid(
                Box(0 + tau, 10 - tau, 0 + tau, 10 - tau, 0 + tau, 6 - tau),
                Box(0 - tau, 10 + tau, 0 - tau, 10 + tau, 0 - tau, 6 + tau));
            var sB = new ToleranceSolid(
                Box(3 + tau, 9 - tau, 2 + tau, 8 - tau, 1 + tau, 7 - tau),
                Box(3 - tau, 9 + tau, 2 - tau, 8 + tau, 1 - tau, 7 + tau));
            var sC = new ToleranceSolid(
                Box(2 + tau, 11 - tau, 1 + tau, 9 - tau, 0 + tau, 8 - tau),
                Box(2 - tau, 11 + tau, 1 - tau, 9 + tau, 0 - tau, 8 + tau));

            ToleranceBooleanExpr a = ToleranceBooleanExpr.Input(0);
            ToleranceBooleanExpr b = ToleranceBooleanExpr.Input(1);
            ToleranceBooleanExpr c = ToleranceBooleanExpr.Input(2);
            ToleranceBooleanExpr expr = ToleranceBooleanExpr.Union(
                ToleranceBooleanExpr.Difference(a, b),
                ToleranceBooleanExpr.Intersection(b, c));

            var op = new ToleranceBandBoolean(new[] { sA, sB, sC }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };
            op.Compute();
            return op;
        }

        /// <summary>
        /// Evaluates a binary difference <c>A \ B</c> directly from nominal meshes using conservative mitered
        /// surface-profile envelopes (<see cref="ToleranceSolid.FromNominal"/>).
        /// </summary>
        public static ToleranceBandBoolean EvaluateDifferenceFromNominal(double tau = 0.1)
        {
            DMesh3 housing = Box(0, 8, 0, 8, 0, 6);
            DMesh3 cutter = Box(2, 6, 2, 6, -1, 7);

            var op = new ToleranceBandBoolean(
                ToleranceSolid.FromNominal(housing, tau),
                ToleranceSolid.FromNominal(cutter, tau),
                ExactMeshBoolean.Operations.Difference) {
                StrictRounding = true
            };
            op.Compute();
            return op;
        }
    }
}
