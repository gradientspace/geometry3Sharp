// Copyright (c) geometry3Sharp contributors. Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1.0.txt
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using gs;

namespace g3
{
    /// <summary>
    /// Kleene strong 3-valued truth value (<c>K_3</c>) for point membership in a tolerance-band (interval) solid.
    /// </summary>
    public enum ToleranceTruthValue : byte
    {
        /// <summary>Point is guaranteed outside the solid for every admissible realization.</summary>
        False = 0,
        /// <summary>Point lies in the tolerance uncertainty band (inside some admissible realizations and outside others).</summary>
        Uncertain = 1,
        /// <summary>Point is guaranteed inside the solid for every admissible realization.</summary>
        True = 2
    }

    /// <summary>
    /// Evaluation semantics used to lift a boolean CSG expression over interval solids <c>[S_i^-, S_i^+]</c>
    /// to 3-valued cell labels (<c>DefiniteOut</c>, <c>Certain</c>, <c>UncertainBand</c>).
    /// </summary>
    public enum ToleranceEvaluationMode
    {
        /// <summary>
        /// Exact pointwise supervaluation (van Fraassen 1966): enumerates all <c>2^|U|</c> concrete truth assignments
        /// over the <c>|U|</c> inputs uncertain at a cell (with early exit once both <c>true</c> and <c>false</c> occur),
        /// eliminating syntactic interval dependency on repeated non-monotone inputs (e.g. <c>(A \ B) U (A ∩ B)</c> or <c>A XOR A</c>).
        /// Cells with <c>|U| &gt; MaxSupervaluationUncertainInputs</c> fall back deterministically to conservative Kleene <c>K_3</c>.
        /// </summary>
        Supervaluation = 0,
        /// <summary>
        /// Kleene strong 3-valued logic (<c>K_3</c>, Kleene 1952): evaluates the expression tree in <c>O(|E|)</c> per cell.
        /// Always sound and pointwise exact on read-once and unate expressions, but may overestimate uncertainty on
        /// expressions with mixed-polarity repeated operands.
        /// </summary>
        Kleene3 = 1
    }

    /// <summary>
    /// How a <see cref="ToleranceSolid"/> supplies its inner and outer conservative envelopes <c>[S^-, S^+]</c>.
    /// </summary>
    public enum ToleranceSolidMode
    {
        /// <summary>Caller supplied explicit inner (<c>S^-</c>, nullable if empty) and outer (<c>S^+</c>) closed meshes (zero offset overhead).</summary>
        ExplicitEnvelopes = 0,
        /// <summary>Exact zero-tolerance datum solid (<c>S^- == S^+ == Nominal</c>; shared as a single mesh in the arrangement).</summary>
        ExactDatum = 1,
        /// <summary>Automatic surface-profile envelopes generated from <c>Nominal</c> and <c>Tolerance</c> via <see cref="MeshMiteredOffset"/> inward/outward.</summary>
        NominalMiteredOffset = 2
    }

    /// <summary>
    /// Execution status of <see cref="ToleranceBandBoolean.Compute"/>.
    /// </summary>
    public enum ToleranceBandStatus
    {
        /// <summary>Tolerance-band boolean completed cleanly (or with non-strict rounding diagnostics when <see cref="ToleranceBandBoolean.StrictRounding"/> is false).</summary>
        Success = 0,
        /// <summary>Invalid inputs or configuration (null/empty inputs, invalid expression, expression tree walk size exceeding 1,000,000 nodes, unbounded void expression, non-finite value, or out-of-range parameters).</summary>
        InvalidInput = 1,
        /// <summary>One or more input meshes are not closed in the winding-number sense.</summary>
        OpenInput = 2,
        /// <summary>Initial status before <see cref="ToleranceBandBoolean.Compute"/> has been called.</summary>
        NotComputed = 3,
        /// <summary><see cref="ToleranceBandBoolean.StrictRounding"/> is true and exact partition rounding audit found remaining defects.</summary>
        RoundingNotClean = 4,
        /// <summary>Exact arrangement piece count exceeded <see cref="ToleranceBandBoolean.MaxPieces"/> (in offset generation or partition) or total AST node visits during cell classification exceeded <see cref="ToleranceBandBoolean.MaxTotalExpressionNodeVisits"/>.</summary>
        BudgetExceeded = 5,
        /// <summary><see cref="ToleranceBandBoolean.Cancellation"/> was requested during computation.</summary>
        Cancelled = 6,
        /// <summary>Input mesh has inconsistent triangle orientation or inside-out shells.</summary>
        InconsistentOrientation = 7,
        /// <summary>Self-intersecting input has inconsistently oriented components under <see cref="ExactMeshBoolean.OrientationModes.ByNesting"/>.</summary>
        SelfIntersectingInconsistent = 8,
        /// <summary>Automatic <see cref="MeshMiteredOffset"/> envelope generation failed on a nominal input.</summary>
        OffsetFailed = 9,
        /// <summary>Exact arrangement detected a non-empty volumetric region where <c>Inner</c> extends outside <c>Outer</c> (<c>S_i^- \ S_i^+ != empty</c>).</summary>
        EnvelopeViolation = 10
    }

    /// <summary>
    /// Kleene strong 3-valued logic (<c>K_3</c>) operators.
    /// </summary>
    public static class ToleranceKleeneOps
    {
        /// <summary>Logical negation in <c>K_3</c>.</summary>
        public static ToleranceTruthValue Not(ToleranceTruthValue a)
        {
            if (a == ToleranceTruthValue.True) return ToleranceTruthValue.False;
            if (a == ToleranceTruthValue.False) return ToleranceTruthValue.True;
            return ToleranceTruthValue.Uncertain;
        }

        /// <summary>Logical disjunction (union) in <c>K_3</c>.</summary>
        public static ToleranceTruthValue Or(ToleranceTruthValue a, ToleranceTruthValue b)
        {
            if (a == ToleranceTruthValue.True || b == ToleranceTruthValue.True) return ToleranceTruthValue.True;
            if (a == ToleranceTruthValue.False && b == ToleranceTruthValue.False) return ToleranceTruthValue.False;
            return ToleranceTruthValue.Uncertain;
        }

        /// <summary>Logical conjunction (intersection) in <c>K_3</c>.</summary>
        public static ToleranceTruthValue And(ToleranceTruthValue a, ToleranceTruthValue b)
        {
            if (a == ToleranceTruthValue.False || b == ToleranceTruthValue.False) return ToleranceTruthValue.False;
            if (a == ToleranceTruthValue.True && b == ToleranceTruthValue.True) return ToleranceTruthValue.True;
            return ToleranceTruthValue.Uncertain;
        }

        /// <summary>Set difference (<c>a &amp;&amp; !b</c>) in <c>K_3</c>.</summary>
        public static ToleranceTruthValue Difference(ToleranceTruthValue a, ToleranceTruthValue b)
        {
            return And(a, Not(b));
        }

        /// <summary>Symmetric difference (XOR) in <c>K_3</c>.</summary>
        public static ToleranceTruthValue Xor(ToleranceTruthValue a, ToleranceTruthValue b)
        {
            if (a == ToleranceTruthValue.Uncertain || b == ToleranceTruthValue.Uncertain)
                return ToleranceTruthValue.Uncertain;
            return (a != b) ? ToleranceTruthValue.True : ToleranceTruthValue.False;
        }
    }

    /// <summary>
    /// Immutable boolean CSG expression over indexed <see cref="ToleranceSolid"/> inputs, supporting both
    /// algebraic expression trees (monotone and non-monotone) and arbitrary <see cref="Func{T, TResult}"/> predicates.
    /// </summary>
    public abstract class ToleranceBooleanExpr
    {
        internal ToleranceBooleanExpr() { }

        /// <summary>Explicit stack frame for iterative AST traversal (avoids stack overflow on deep chains).</summary>
        internal struct EvalFrame
        {
            public readonly ToleranceBooleanExpr Node;
            public readonly byte State;
            public EvalFrame(ToleranceBooleanExpr node, byte state) { Node = node; State = state; }
        }

        /// <summary>Evaluates the expression under Kleene strong 3-valued logic (<c>K_3</c>).</summary>
        public abstract ToleranceTruthValue EvalKleene(ToleranceTruthValue[] states);

        /// <summary>Evaluates the expression on a concrete boolean occupancy vector.</summary>
        public abstract bool EvalConcrete(bool[] states);

        /// <summary>
        /// Collects all solid indices referenced by this expression into <paramref name="indices"/> iteratively.
        /// Returns <c>true</c> if the expression references all inputs implicitly (an opaque <see cref="Custom"/>
        /// predicate without an explicit referenced-index list).
        /// </summary>
        internal bool CollectReferencedInputs(HashSet<int> indices)
        {
            var visited = new HashSet<ToleranceBooleanExpr>();
            var stack = new Stack<ToleranceBooleanExpr>();
            stack.Push(this);
            bool referencesAll = false;
            while (stack.Count > 0) {
                ToleranceBooleanExpr cur = stack.Pop();
                if (!visited.Add(cur))
                    continue;
                if (cur is InputNode inp) {
                    indices.Add(inp.Index);
                } else if (cur is NotNode not) {
                    stack.Push(not.Child);
                } else if (cur is BinaryNode bin) {
                    stack.Push(bin.Right);
                    stack.Push(bin.Left);
                } else if (cur is CustomNode) {
                    referencesAll = true;
                } else {
                    if (cur.CollectReferencedInputsFallback(indices))
                        referencesAll = true;
                }
            }
            return referencesAll;
        }

        internal virtual bool CollectReferencedInputsFallback(HashSet<int> indices) => true;

        /// <summary>
        /// Returns the number of AST nodes visited by one concrete evaluation (saturated at <paramref name="cap"/>),
        /// computed iteratively and memoized per node object so deep or DAG-shared expressions
        /// never overflow the stack or incur exponential work during size checking.
        /// </summary>
        internal long ComputeTreeWalkSize(Dictionary<ToleranceBooleanExpr, long> memo, long cap)
        {
            var stack = new Stack<EvalFrame>();
            stack.Push(new EvalFrame(this, 0));
            while (stack.Count > 0) {
                EvalFrame f = stack.Pop();
                ToleranceBooleanExpr node = f.Node;
                if (f.State == 0) {
                    if (memo.ContainsKey(node))
                        continue;
                    if (node is InputNode || node is CustomNode) {
                        memo[node] = 1L;
                    } else if (node is NotNode not) {
                        stack.Push(new EvalFrame(not, 1));
                        stack.Push(new EvalFrame(not.Child, 0));
                    } else if (node is BinaryNode bin) {
                        stack.Push(new EvalFrame(bin, 1));
                        stack.Push(new EvalFrame(bin.Right, 0));
                        stack.Push(new EvalFrame(bin.Left, 0));
                    } else {
                        memo[node] = 1L;
                    }
                } else {
                    if (memo.ContainsKey(node))
                        continue;
                    if (node is NotNode not) {
                        long c = memo[not.Child];
                        memo[not] = c >= cap ? cap : c + 1L;
                    } else if (node is BinaryNode bin) {
                        long l = memo[bin.Left];
                        long r = memo[bin.Right];
                        memo[bin] = (l >= cap || r >= cap || l > cap - 1L - r) ? cap : (1L + l + r);
                    }
                }
            }
            return memo[this];
        }

        internal bool EvalConcreteIterative(bool[] states, Stack<EvalFrame> frames, Stack<bool> vals)
        {
            frames.Clear();
            vals.Clear();
            frames.Push(new EvalFrame(this, 0));
            while (frames.Count > 0) {
                EvalFrame f = frames.Pop();
                ToleranceBooleanExpr node = f.Node;
                if (f.State == 0) {
                    if (node is InputNode inp) {
                        vals.Push(states[inp.Index]);
                    } else if (node is NotNode not) {
                        frames.Push(new EvalFrame(not, 1));
                        frames.Push(new EvalFrame(not.Child, 0));
                    } else if (node is BinaryNode bin) {
                        frames.Push(new EvalFrame(bin, 1));
                        frames.Push(new EvalFrame(bin.Right, 0));
                        frames.Push(new EvalFrame(bin.Left, 0));
                    } else if (node is CustomNode cust) {
                        vals.Push(cust.EvalConcreteLeaf(states));
                    } else {
                        vals.Push(node.EvalConcrete(states));
                    }
                } else {
                    if (node is NotNode) {
                        vals.Push(!vals.Pop());
                    } else if (node is BinaryNode bin) {
                        bool b = vals.Pop();
                        bool a = vals.Pop();
                        vals.Push(bin.ApplyConcrete(a, b));
                    }
                }
            }
            return vals.Pop();
        }

        internal ToleranceTruthValue EvalKleeneIterative(
            ToleranceTruthValue[] states, Stack<EvalFrame> frames, Stack<ToleranceTruthValue> vals)
        {
            frames.Clear();
            vals.Clear();
            frames.Push(new EvalFrame(this, 0));
            while (frames.Count > 0) {
                EvalFrame f = frames.Pop();
                ToleranceBooleanExpr node = f.Node;
                if (f.State == 0) {
                    if (node is InputNode inp) {
                        vals.Push(states[inp.Index]);
                    } else if (node is NotNode not) {
                        frames.Push(new EvalFrame(not, 1));
                        frames.Push(new EvalFrame(not.Child, 0));
                    } else if (node is BinaryNode bin) {
                        frames.Push(new EvalFrame(bin, 1));
                        frames.Push(new EvalFrame(bin.Right, 0));
                        frames.Push(new EvalFrame(bin.Left, 0));
                    } else if (node is CustomNode cust) {
                        vals.Push(cust.EvalKleeneLeaf(states));
                    } else {
                        vals.Push(node.EvalKleene(states));
                    }
                } else {
                    if (node is NotNode) {
                        vals.Push(ToleranceKleeneOps.Not(vals.Pop()));
                    } else if (node is BinaryNode bin) {
                        ToleranceTruthValue b = vals.Pop();
                        ToleranceTruthValue a = vals.Pop();
                        vals.Push(bin.ApplyKleene(a, b));
                    }
                }
            }
            return vals.Pop();
        }

        /// <summary>Leaf node referencing input solid <paramref name="index"/> (0-based).</summary>
        public static ToleranceBooleanExpr Input(int index)
        {
            return new InputNode(index);
        }

        /// <summary>Boolean union (<c>a OR b</c>).</summary>
        public static ToleranceBooleanExpr Union(ToleranceBooleanExpr a, ToleranceBooleanExpr b)
        {
            return new BinaryNode(BinaryOp.Union, a, b);
        }

        /// <summary>N-ary boolean union folded left-to-right.</summary>
        public static ToleranceBooleanExpr Union(params ToleranceBooleanExpr[] terms)
        {
            if (terms == null || terms.Length == 0)
                throw new ArgumentException("Union requires at least one expression.", nameof(terms));
            if (terms[0] == null)
                throw new ArgumentNullException(nameof(terms), "Union term 0 is null.");
            ToleranceBooleanExpr acc = terms[0];
            for (int i = 1; i < terms.Length; ++i)
                acc = Union(acc, terms[i]);
            return acc;
        }

        /// <summary>Boolean intersection (<c>a AND b</c>).</summary>
        public static ToleranceBooleanExpr Intersection(ToleranceBooleanExpr a, ToleranceBooleanExpr b)
        {
            return new BinaryNode(BinaryOp.Intersection, a, b);
        }

        /// <summary>N-ary boolean intersection folded left-to-right.</summary>
        public static ToleranceBooleanExpr Intersection(params ToleranceBooleanExpr[] terms)
        {
            if (terms == null || terms.Length == 0)
                throw new ArgumentException("Intersection requires at least one expression.", nameof(terms));
            if (terms[0] == null)
                throw new ArgumentNullException(nameof(terms), "Intersection term 0 is null.");
            ToleranceBooleanExpr acc = terms[0];
            for (int i = 1; i < terms.Length; ++i)
                acc = Intersection(acc, terms[i]);
            return acc;
        }

        /// <summary>Boolean set difference (<c>a AND NOT b</c>).</summary>
        public static ToleranceBooleanExpr Difference(ToleranceBooleanExpr a, ToleranceBooleanExpr b)
        {
            return new BinaryNode(BinaryOp.Difference, a, b);
        }

        /// <summary>Boolean symmetric difference (<c>a XOR b</c>).</summary>
        public static ToleranceBooleanExpr SymmetricDifference(ToleranceBooleanExpr a, ToleranceBooleanExpr b)
        {
            return new BinaryNode(BinaryOp.SymmetricDifference, a, b);
        }

        /// <summary>Boolean complement (<c>NOT a</c>). Must be used inside a bounded expression so void evaluates to <c>false</c>.</summary>
        public static ToleranceBooleanExpr Complement(ToleranceBooleanExpr a)
        {
            return new NotNode(a);
        }

        /// <summary>
        /// Wraps an arbitrary concrete boolean predicate <c>Func&lt;bool[], bool&gt;</c>.
        /// All input solids are treated as referenced so omitted indices can never break soundness.
        /// Under <see cref="ToleranceEvaluationMode.Supervaluation"/>, exact pointwise supervaluation is computed over
        /// uncertain inputs up to <see cref="ToleranceBandBoolean.MaxSupervaluationUncertainInputs"/>,
        /// <see cref="ToleranceBandBoolean.MaxSupervaluationEvaluations"/>, and the supervaluation node-visit share
        /// (<c>MaxTotalExpressionNodeVisits / 2</c>); beyond those supervaluation caps (or under
        /// <see cref="ToleranceEvaluationMode.Kleene3"/>), any cell with at least one uncertain input conservatively
        /// evaluates to <see cref="ToleranceTruthValue.Uncertain"/>. If total definite and Kleene AST node visits reach
        /// <see cref="ToleranceBandBoolean.MaxTotalExpressionNodeVisits"/>, <see cref="ToleranceBandBoolean.Compute"/>
        /// aborts cleanly with <see cref="ToleranceBandStatus.BudgetExceeded"/>.
        /// Each invocation receives a defensive copy of all <c>Solids.Count</c> input states, so both the copy cost and
        /// the per-call runtime cost of <paramref name="predicate"/> scale with the input count and are the caller's responsibility.
        /// </summary>
        /// <param name="predicate">Concrete membership predicate mapping input occupancy booleans to result occupancy.</param>
        public static ToleranceBooleanExpr Custom(Func<bool[], bool> predicate)
        {
            return new CustomNode(predicate);
        }

        sealed class InputNode : ToleranceBooleanExpr
        {
            internal readonly int Index;

            public InputNode(int index)
            {
                Index = index;
            }

            public override ToleranceTruthValue EvalKleene(ToleranceTruthValue[] states)
            {
                return states[Index];
            }

            public override bool EvalConcrete(bool[] states)
            {
                return states[Index];
            }
        }

        sealed class NotNode : ToleranceBooleanExpr
        {
            internal readonly ToleranceBooleanExpr Child;

            public NotNode(ToleranceBooleanExpr child)
            {
                if (child == null) throw new ArgumentNullException(nameof(child));
                Child = child;
            }

            public override ToleranceTruthValue EvalKleene(ToleranceTruthValue[] states)
            {
                return EvalKleeneIterative(states, new Stack<EvalFrame>(), new Stack<ToleranceTruthValue>());
            }

            public override bool EvalConcrete(bool[] states)
            {
                return EvalConcreteIterative(states, new Stack<EvalFrame>(), new Stack<bool>());
            }
        }

        enum BinaryOp
        {
            Union = 0,
            Intersection = 1,
            Difference = 2,
            SymmetricDifference = 3
        }

        sealed class BinaryNode : ToleranceBooleanExpr
        {
            internal readonly BinaryOp Op;
            internal readonly ToleranceBooleanExpr Left;
            internal readonly ToleranceBooleanExpr Right;

            public BinaryNode(BinaryOp op, ToleranceBooleanExpr left, ToleranceBooleanExpr right)
            {
                if (left == null) throw new ArgumentNullException(nameof(left));
                if (right == null) throw new ArgumentNullException(nameof(right));
                Op = op;
                Left = left;
                Right = right;
            }

            internal ToleranceTruthValue ApplyKleene(ToleranceTruthValue a, ToleranceTruthValue b)
            {
                if (Op == BinaryOp.Union) return ToleranceKleeneOps.Or(a, b);
                if (Op == BinaryOp.Intersection) return ToleranceKleeneOps.And(a, b);
                if (Op == BinaryOp.Difference) return ToleranceKleeneOps.Difference(a, b);
                return ToleranceKleeneOps.Xor(a, b);
            }

            internal bool ApplyConcrete(bool a, bool b)
            {
                if (Op == BinaryOp.Union) return a || b;
                if (Op == BinaryOp.Intersection) return a && b;
                if (Op == BinaryOp.Difference) return a && !b;
                return a ^ b;
            }

            public override ToleranceTruthValue EvalKleene(ToleranceTruthValue[] states)
            {
                return EvalKleeneIterative(states, new Stack<EvalFrame>(), new Stack<ToleranceTruthValue>());
            }

            public override bool EvalConcrete(bool[] states)
            {
                return EvalConcreteIterative(states, new Stack<EvalFrame>(), new Stack<bool>());
            }
        }

        sealed class CustomNode : ToleranceBooleanExpr
        {
            readonly Func<bool[], bool> predicate;

            public CustomNode(Func<bool[], bool> predicate)
            {
                if (predicate == null) throw new ArgumentNullException(nameof(predicate));
                this.predicate = predicate;
            }

            internal ToleranceTruthValue EvalKleeneLeaf(ToleranceTruthValue[] states)
            {
                for (int i = 0; i < states.Length; ++i) {
                    if (states[i] == ToleranceTruthValue.Uncertain)
                        return ToleranceTruthValue.Uncertain;
                }
                var concrete = new bool[states.Length];
                for (int i = 0; i < states.Length; ++i)
                    concrete[i] = (states[i] == ToleranceTruthValue.True);
                return predicate(concrete) ? ToleranceTruthValue.True : ToleranceTruthValue.False;
            }

            internal bool EvalConcreteLeaf(bool[] states)
            {
                var copy = new bool[states.Length];
                Array.Copy(states, copy, states.Length);
                return predicate(copy);
            }

            public override ToleranceTruthValue EvalKleene(ToleranceTruthValue[] states) => EvalKleeneLeaf(states);

            public override bool EvalConcrete(bool[] states) => EvalConcreteLeaf(states);
        }
    }

    /// <summary>
    /// An interval solid <c>[S^-, S^+]</c> representing every admissible realization <c>S</c> satisfying
    /// <c>S^- &lt;= S &lt;= S^+</c> (Requicha 1983; Qi &amp; Shapiro 2006).
    ///
    /// <para>
    /// <b>Scope (ISO 1101 Surface-Profile Tolerance vs. Rigid-Body Stack-Up):</b>
    /// Static offset envelopes <c>[S^-, S^+]</c> are mathematically exact for <b>independent surface-profile /
    /// manufacturing-envelope tolerances</b> (<c>+/- tau</c>, ISO 1101 / ASME Y14.5 profile-of-a-surface).
    /// They do <b>not</b> model rigid-body assembly translation/rotation coupling (datum-frame / T-Map stack-up):
    /// static envelopes remain 100% sound for rigid shifts contained in the envelope, but overestimate volume variance
    /// because opposite faces of a rigid body cannot expand simultaneously.
    /// </para>
    /// <para>
    /// <b>Translational <c>L_2</c> vs. <c>L_infinity</c> Guardrail:</b>
    /// A normal surface offset of distance <c>tau</c> encloses every rigid translation <c>delta</c> with Euclidean norm
    /// <c>||delta||_2 &lt;= tau</c>, but does <b>not</b> enclose an axis-aligned <c>L_infinity</c> box shift
    /// <c>||delta||_inf &lt;= tau</c> on non-axis-aligned faces (diagonals reach <c>sqrt(3) * tau</c> in 3D, or
    /// <c>sqrt(2) * tau</c> in 2D). Callers modeling per-axis <c>L_infinity</c> shifts must inflate <c>tau</c> by
    /// <c>sqrt(3)</c> in 3D (or <c>sqrt(2)</c> in 2D).
    /// </para>
    /// </summary>
    public sealed class ToleranceSolid
    {
        /// <summary>Input envelope supply mode.</summary>
        public ToleranceSolidMode Mode { get; }

        /// <summary>Inner conservative solid envelope <c>S^-</c> (null when <c>Mode == NominalMiteredOffset</c> prior to evaluation, or when the inner solid is empty <c>S^- = empty</c>).</summary>
        public DMesh3 Inner { get; }

        /// <summary>Outer conservative solid envelope <c>S^+</c> (null when <c>Mode == NominalMiteredOffset</c> prior to evaluation).</summary>
        public DMesh3 Outer { get; }

        /// <summary>Optional nominal solid mesh (set for <see cref="FromNominal"/> and <see cref="ExactDatum"/>).</summary>
        public DMesh3 Nominal { get; }

        /// <summary>Surface-profile half-tolerance <c>tau &gt;= 0</c> (0 for exact datums and explicit caller envelopes).</summary>
        public double Tolerance { get; }

        /// <summary>Miter clamp ratio forwarded to <see cref="MeshMiteredOffset.MiterLimit"/> in <see cref="ToleranceSolidMode.NominalMiteredOffset"/> mode.</summary>
        public double MiterLimit { get; }

        /// <summary>True when <c>Mode == ExplicitEnvelopes</c> and <see cref="Inner"/> is null (representing an empty inner core <c>S^- = empty</c>).</summary>
        public bool InnerIsEmpty => Mode == ToleranceSolidMode.ExplicitEnvelopes && Inner == null;

        /// <summary>
        /// Creates a <see cref="ToleranceSolid"/> directly from caller-supplied inner (<c>S^-</c>) and outer (<c>S^+</c>)
        /// closed solid envelopes with zero offset-generation overhead.
        /// Pass <paramref name="inner"/> = <c>null</c> to represent an empty inner core (<c>S^- = empty</c>), or pass
        /// the same mesh reference for both arguments to represent a zero-tolerance exact datum.
        /// </summary>
        /// <param name="inner">Conservative inner solid <c>S^-</c> (must be contained in <paramref name="outer"/>), or <c>null</c> for <c>S^- = empty</c>.</param>
        /// <param name="outer">Conservative outer solid <c>S^+</c> (required non-null closed solid).</param>
        public ToleranceSolid(DMesh3 inner, DMesh3 outer)
        {
            Inner = inner;
            Outer = outer;
            Nominal = ReferenceEquals(inner, outer) ? outer : null;
            Tolerance = 0.0;
            MiterLimit = 4.0;
            Mode = (outer != null && ReferenceEquals(inner, outer))
                ? ToleranceSolidMode.ExactDatum
                : ToleranceSolidMode.ExplicitEnvelopes;
        }

        ToleranceSolid(ToleranceSolidMode mode, DMesh3 nominal, DMesh3 inner, DMesh3 outer, double tolerance, double miterLimit)
        {
            Mode = mode;
            Nominal = nominal;
            Inner = inner;
            Outer = outer;
            Tolerance = tolerance;
            MiterLimit = miterLimit;
        }

        /// <summary>
        /// Creates an exact zero-tolerance datum solid (<c>S^- = S^+ = nominal</c>).
        /// Shared as a single mesh in <see cref="ExactMeshPartition"/> with zero offset overhead.
        /// </summary>
        public static ToleranceSolid ExactDatum(DMesh3 nominal)
        {
            return new ToleranceSolid(ToleranceSolidMode.ExactDatum, nominal, nominal, nominal, 0.0, 4.0);
        }

        /// <summary>
        /// Exact binary64 dyadic safety factor (<c>9 / 8 = 1.125</c>) applied to <c>tolerance</c> in
        /// <see cref="TryBuildMiteredEnvelopes"/> so <c>d_pad = 1.125 * tau</c> stays bit-exact under <c>2^k</c> scaling.
        /// Each safe-rounding pass inside <see cref="MeshMiteredOffset"/> moves every surface point by at most
        /// <c>0.05 * d_pad</c>, so the two passes consume at most <c>2 * 0.05 * 1.125 * tau = 0.1125 * tau</c>;
        /// the remaining <c>0.0125 * tau</c> is empirical headroom for floating-point plane-intersection construction
        /// error (which does not have a formal worst-case bound; empirically verified with no violations across
        /// ~150 adversarial shapes, tolerances, and scales).
        /// </summary>
        internal const double ConservativeOffsetPadFactor = 1.125;

        /// <summary>
        /// Creates a tolerance solid whose padded inward (<c>S^-</c>) and outward (<c>S^+</c>) surface-profile
        /// envelopes enclosing <c>+/- tolerance</c> are generated automatically by <see cref="MeshMiteredOffset"/>
        /// during <see cref="ToleranceBandBoolean.Compute"/> at dyadic offset distance <c>(9/8) * tolerance</c>
        /// (covering the <c>2 * 0.05 * d_pad = 0.1125 * tau</c> worst-case two-pass safe-rounding displacement plus
        /// <c>0.0125 * tau</c> empirical headroom for plane-intersection construction error).
        /// If <paramref name="tolerance"/> is <c>0.0</c>, behaves as <see cref="ExactDatum"/> with zero offset overhead
        /// (and <paramref name="miterLimit"/> is unused).
        /// </summary>
        /// <param name="nominal">Nominal closed, positively oriented solid mesh (never modified).</param>
        /// <param name="tolerance">Surface-profile half-tolerance <c>tau &gt;= 0</c>.</param>
        /// <param name="miterLimit">Maximum miter extrusion ratio in <c>[1, 1e4]</c> (default <c>4.0</c>; ignored when <paramref name="tolerance"/> is <c>0.0</c>).</param>
        public static ToleranceSolid FromNominal(DMesh3 nominal, double tolerance, double miterLimit = 4.0)
        {
            if (tolerance == 0.0)
                return new ToleranceSolid(ToleranceSolidMode.ExactDatum, nominal, nominal, nominal, 0.0, miterLimit);
            return new ToleranceSolid(ToleranceSolidMode.NominalMiteredOffset, nominal, null, null, tolerance, miterLimit);
        }

        /// <summary>
        /// Materializes padded mitered surface-profile envelopes (<c>S^-</c>, <c>S^+</c>) around
        /// <paramref name="nominal"/> using <see cref="MeshMiteredOffset"/> so callers can reuse the prebuilt
        /// envelopes across multiple <see cref="ToleranceBandBoolean"/> expressions without recomputing offsets.
        /// <para>
        /// For <paramref name="tolerance"/> &gt; 0, offsets are built at the exact dyadic distance
        /// <c>d_pad = (9/8) * tolerance = 1.125 * tolerance</c>, preserving exact <c>2^k</c> scale bit-identity.
        /// When <paramref name="safeRounding"/> is true, the two safe-rounding passes inside
        /// <see cref="MeshMiteredOffset"/> move every surface point by at most <c>2 * 0.05 * d_pad = 0.1125 * tau</c>,
        /// leaving <c>0.0125 * tau</c> empirical headroom for floating-point plane-intersection construction error
        /// (which has no formal worst-case bound; callers needing a formal surface-separation proof should verify
        /// separation or supply explicit envelopes via <see cref="ToleranceSolid(DMesh3, DMesh3)"/>). Passing
        /// <paramref name="safeRounding"/> = <c>false</c> skips <see cref="MeshMiteredOffset"/>'s safe-rounding checks.
        /// </para>
        /// </summary>
        public static bool TryBuildMiteredEnvelopes(
            DMesh3 nominal,
            double tolerance,
            out ToleranceSolid solid,
            out ToleranceBandStatus status,
            out string error,
            double miterLimit = 4.0,
            bool safeRounding = true,
            long maxPieces = 0,
            CancellationToken cancellation = default)
        {
            solid = null;
            if (cancellation.IsCancellationRequested) {
                status = ToleranceBandStatus.Cancelled;
                error = "cancelled";
                return false;
            }
            if (nominal == null || nominal.TriangleCount == 0) {
                status = ToleranceBandStatus.InvalidInput;
                error = "nominal mesh is null or empty";
                return false;
            }
            if (!MathUtil.IsFinite(tolerance) || tolerance < 0.0) {
                status = ToleranceBandStatus.InvalidInput;
                error = "tolerance must be finite and non-negative";
                return false;
            }
            if (maxPieces < 0) {
                status = ToleranceBandStatus.InvalidInput;
                error = "maxPieces must not be negative";
                return false;
            }
            if (tolerance == 0.0) {
                solid = ExactDatum(nominal);
                status = ToleranceBandStatus.Success;
                error = null;
                return true;
            }
            if (!MathUtil.IsFinite(miterLimit) || miterLimit < 1.0 || miterLimit > 1e4) {
                status = ToleranceBandStatus.InvalidInput;
                error = "miterLimit must be finite and in [1, 1e4]";
                return false;
            }
            double paddedTolerance = tolerance * ConservativeOffsetPadFactor;
            if (!MathUtil.IsFinite(paddedTolerance)) {
                status = ToleranceBandStatus.InvalidInput;
                error = "padded tolerance overflows finite double range";
                return false;
            }

            var opOut = new MeshMiteredOffset {
                Mesh = nominal,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = paddedTolerance,
                MiterLimit = miterLimit,
                SafeRounding = safeRounding,
                MaxPieces = maxPieces,
                Cancellation = cancellation
            };
            bool okOut = opOut.Compute();
            if (!okOut || opOut.Status != MeshMiteredOffset.OffsetStatus.Success || opOut.Result == null) {
                status = ToleranceBandBoolean.MapOffsetStatus(opOut.Status);
                error = "outward mitered offset failed: " + opOut.Error;
                return false;
            }

            var opIn = new MeshMiteredOffset {
                Mesh = nominal,
                Mode = MeshMiteredOffset.OffsetModes.Inward,
                Distance = paddedTolerance,
                MiterLimit = miterLimit,
                SafeRounding = safeRounding,
                MaxPieces = maxPieces,
                Cancellation = cancellation
            };
            bool okIn = opIn.Compute();
            DMesh3 inner;
            if (opIn.Status == MeshMiteredOffset.OffsetStatus.Empty) {
                inner = null;
            } else if (okIn && opIn.Status == MeshMiteredOffset.OffsetStatus.Success && opIn.Result != null) {
                inner = opIn.Result;
            } else {
                status = ToleranceBandBoolean.MapOffsetStatus(opIn.Status);
                error = "inward mitered offset failed: " + opIn.Error;
                return false;
            }

            solid = new ToleranceSolid(ToleranceSolidMode.ExplicitEnvelopes, nominal, inner, opOut.Result, tolerance, miterLimit);
            status = ToleranceBandStatus.Success;
            error = null;
            return true;
        }
    }

    /// <summary>
    /// Certified 3-valued tolerance-band (interval-solid) boolean evaluator built as a standalone consumer of
    /// <see cref="ExactMeshPartition"/> and <see cref="MeshMiteredOffset"/>.
    ///
    /// <para>
    /// Given <c>N</c> interval solids <c>[S_i^-, S_i^+]</c> and an arbitrary boolean expression <c>F(S_1, ..., S_N)</c>,
    /// a single exact arrangement partition classifies <c>R^3</c> into three conformal regions. The exact 3-valued
    /// containment (<c>Certain &lt;= F(S) &lt;= Possible</c>) and certified volume enclosures hold for the <b>exact
    /// unrounded arrangement cells</b>; the extracted meshes (<see cref="CertainMesh"/>, <see cref="UncertainBandMesh"/>,
    /// <see cref="PossibleMesh"/>) are rounded onto IEEE-754 <c>double</c> coordinates within <see cref="MaxRoundingBound"/>
    /// (bounded by <see cref="RoundingMaxDisplacement"/> times each component diagonal, default <c>1e-5 * diag</c>) and are
    /// guaranteed closed, 2-manifold, and defect-free when <see cref="RoundingClean"/> is <c>true</c>:
    /// <list type="bullet">
    ///   <item><description><see cref="CertainMesh"/> (<c>Mat = 1</c>): rounded boundary of the exact region guaranteed inside <c>F(S_1, ..., S_N)</c> for every admissible realization <c>S_i^- &lt;= S_i &lt;= S_i^+</c>.</description></item>
    ///   <item><description><see cref="UncertainBandMesh"/> (<c>Mat = 2</c>): rounded boundary of the exact 3D tolerance uncertainty shell.</description></item>
    ///   <item><description><see cref="PossibleMesh"/> (<c>Mat in {1, 2}</c>): rounded boundary of the exact superset of <c>F(S_1, ..., S_N)</c>, extracted directly from the conformal complex without a second boolean.</description></item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// <b>Certified Volume Enclosures:</b>
    /// <see cref="CertainVolume"/>, <see cref="UncertainVolume"/>, <see cref="PossibleVolume"/>, and
    /// <see cref="VolumeInterval"/> (<c>[CertainVolume.Lo, PossibleVolume.Hi]</c>) are outward-rounded enclosures of the
    /// <b>exact unrounded arrangement regions</b> (not the rounded mesh volumes), computed via
    /// <see cref="ExactMeshPartition.ExactMaterialVolumes"/> and <c>ExactInterval.AddNonNegative</c>
    /// (zero <c>Math.BitIncrement</c>, <c>net48</c>-safe, bit-exact under <c>2^k</c> scaling).
    /// </para>
    ///
    /// <para>
    /// <b>Honest Scope &amp; Limitations:</b>
    /// Static offset envelopes <c>[S_i^-, S_i^+]</c> certify <b>independent surface-profile / manufacturing-envelope
    /// tolerances</b> (<c>+/- tau</c>, ISO 1101 / Requicha 1983), <b>not</b> rigid-body assembly translation/rotation
    /// stack-up (Davidson–Shah T-Maps / kinematic datum chains). Static envelopes remain 100% sound for rigid shifts
    /// enclosed within the envelope (<c>||delta||_2 &lt;= tau</c>, or <c>||delta||_inf &lt;= tau / sqrt(3)</c> in 3D),
    /// but overestimate volume variance of pure rigid shifts because they relax opposite-face coupling.
    /// When <see cref="StrictRounding"/> is <c>false</c> (the default), <see cref="Status"/> may be
    /// <see cref="ToleranceBandStatus.Success"/> even when <see cref="RoundingClean"/> is <c>false</c>; set
    /// <see cref="StrictRounding"/> = <c>true</c> to fail with <see cref="ToleranceBandStatus.RoundingNotClean"/> instead.
    /// </para>
    /// </summary>
    public sealed class ToleranceBandBoolean
    {
        /// <summary>Material ID for points guaranteed outside the boolean result (void).</summary>
        public const int MaterialDefiniteOut = 0;

        /// <summary>Material ID for points guaranteed inside the boolean result (<see cref="CertainMesh"/>).</summary>
        public const int MaterialCertain = 1;

        /// <summary>Material ID for points inside the uncertainty band (<see cref="UncertainBandMesh"/>).</summary>
        public const int MaterialUncertain = 2;

        /// <summary>Input interval solids (shallow snapshot taken at construction; inputs are never modified).</summary>
        public IReadOnlyList<ToleranceSolid> Solids { get; }

        /// <summary>Boolean CSG expression evaluated over <see cref="Solids"/>.</summary>
        public ToleranceBooleanExpr Expression { get; }

        /// <summary>3-valued evaluation semantics (default <see cref="ToleranceEvaluationMode.Supervaluation"/>).</summary>
        public ToleranceEvaluationMode EvaluationMode { get; set; } = ToleranceEvaluationMode.Supervaluation;

        /// <summary>
        /// Deterministic cap on the number of simultaneously uncertain referenced inputs <c>|U|</c> per distinct
        /// 3-valued cell state for exact <c>2^|U|</c> truth-table supervaluation (default <c>10</c>, valid range <c>[0, 20]</c>).
        /// Cells with <c>|U| &gt; MaxSupervaluationUncertainInputs</c> fall back deterministically to conservative
        /// Kleene <c>K_3</c> (or conservative <see cref="ToleranceTruthValue.Uncertain"/> for opaque custom predicates)
        /// and increment <see cref="Counts"/><c>["kleene_fallback_cells"]</c>.
        /// </summary>
        public int MaxSupervaluationUncertainInputs { get; set; } = 10;

        /// <summary>Maximum allowed AST node walk size per single concrete evaluation (protects against DAG-doubling bombs).</summary>
        internal const long MaxExpressionTreeWalkSize = 1000000L;

        /// <summary>
        /// Finite total AST node-visit work cap across all void, definite, Kleene, and supervaluation evaluations in a single
        /// <see cref="Compute"/> call (default <c>50,000,000</c>; must be <c>&gt;= 1</c>).
        /// Half of this budget (<c>MaxTotalExpressionNodeVisits / 2</c>) is reserved as the supervaluation node-visit share
        /// before falling back soundly to Kleene <c>K_3</c>; reaching the full budget during definite or Kleene classification
        /// aborts cleanly with <see cref="ToleranceBandStatus.BudgetExceeded"/>.
        /// Plain unions of <c>N</c> disjoint toleranced inputs cost roughly <c>8 * N^2</c> visits, so the default <c>50,000,000</c>
        /// covers up to roughly <c>2,500</c> toleranced inputs and can be raised here for larger unions.
        /// </summary>
        public long MaxTotalExpressionNodeVisits { get; set; } = 50000000L;

        /// <summary>
        /// Total evaluation budget across all distinct uncertain cell states during <see cref="ToleranceEvaluationMode.Supervaluation"/>
        /// (default <c>1,000,000</c>; <c>0</c> = no evaluation-count cap). Independently of this setting (including when set to <c>0</c>),
        /// supervaluation node visits are capped at <c>MaxTotalExpressionNodeVisits / 2</c> and total AST node visits across all
        /// definite, Kleene, and supervaluation evaluations in a single <see cref="Compute"/> call are capped at
        /// <see cref="MaxTotalExpressionNodeVisits"/> (with per-evaluation AST walk size capped at <c>1,000,000</c>). Reaching the
        /// supervaluation evaluation or node-visit cap falls back soundly to Kleene <c>K_3</c> and increments
        /// <see cref="Counts"/><c>["kleene_fallback_cells"]</c>; this fallback preserves soundness (<c>Certain &lt;= F(S) &lt;= Possible</c>)
        /// but can widen the uncertainty band (for example, an always-false expression such as <c>x XOR x</c> widens to its Kleene envelope
        /// instead of zero volume). Reaching <see cref="MaxTotalExpressionNodeVisits"/> during definite or Kleene classification aborts
        /// cleanly with <see cref="ToleranceBandStatus.BudgetExceeded"/>.
        /// The per-call runtime cost of any user-supplied <see cref="ToleranceBooleanExpr.Custom"/> predicate is the
        /// caller's responsibility. Must not be negative.
        /// </summary>
        public long MaxSupervaluationEvaluations { get; set; } = 1000000;

        /// <summary>
        /// When true (default), fails with <see cref="ToleranceBandStatus.EnvelopeViolation"/> if the exact arrangement
        /// discovers any non-empty 3D cell inside <c>Inner</c> and outside <c>Outer</c> (<c>S_i^- \ S_i^+ != empty</c>).
        /// When false, any cell where <c>Inner</c> extends outside <c>Outer</c> is conservatively classified as
        /// <see cref="ToleranceTruthValue.Uncertain"/> (never <see cref="ToleranceTruthValue.True"/>).
        /// </summary>
        public bool VerifyEnvelopeContainment { get; set; } = true;

        /// <summary>
        /// Input orientation handling mode forwarded to <see cref="ExactMeshPartition.Orientation"/>
        /// (default <see cref="ExactMeshBoolean.OrientationModes.Refuse"/>, which also rejects consistently inside-out
        /// closed shells in <see cref="ToleranceSolidMode.ExplicitEnvelopes"/> and <see cref="ToleranceSolidMode.ExactDatum"/> modes;
        /// note that <see cref="MeshMiteredOffset"/> used by <see cref="ToleranceSolid.FromNominal"/> always refuses inside-out inputs).
        /// </summary>
        public ExactMeshBoolean.OrientationModes Orientation { get; set; } = ExactMeshBoolean.OrientationModes.Refuse;

        /// <summary>Maximum allowed exact arrangement piece count (<c>0</c> = unlimited), forwarded to both <see cref="MeshMiteredOffset"/> and <see cref="ExactMeshPartition"/>.</summary>
        public long MaxPieces { get; set; } = 0;

        /// <summary>When true (default), simplifies coplanar flat regions per interface sheet in <see cref="ExactMeshPartition"/>.</summary>
        public bool SimplifyFlatRegions { get; set; } = true;

        /// <summary>When true (default), applies coupled safe rounding in <see cref="ExactMeshPartition"/> and <see cref="MeshMiteredOffset"/>.</summary>
        public bool SafeRounding { get; set; } = true;

        /// <summary>
        /// When true, fails with <see cref="ToleranceBandStatus.RoundingNotClean"/> if global exact audit finds remaining
        /// defects (default <c>false</c>, matching <see cref="ExactMeshPartition.StrictRounding"/>: with <c>false</c>,
        /// <see cref="Status"/> can be <see cref="ToleranceBandStatus.Success"/> while <see cref="RoundingClean"/> is <c>false</c>).
        /// </summary>
        public bool StrictRounding { get; set; } = false;

        /// <summary>
        /// When true (opt-in; default <c>false</c>), forwards <see cref="ExactMeshPartition.AbsorbThinCells"/> = true.
        /// Defaults to <c>false</c> so 3-valued containment (<c>Certain &lt;= F(S) &lt;= Possible</c>) and certified volume
        /// enclosures are never relaxed by sub-4-ulp cell re-labeling; if enabled and <c>Counts["absorbed_cells"] &gt; 0</c>,
        /// sub-4-ulp absorbed cells may slightly relax exact set/volume containment.
        /// </summary>
        public bool AbsorbThinCells { get; set; } = false;

        /// <summary>Maximum allowed rounding displacement as a fraction of each connected component's diagonal (default <c>1e-5</c>).</summary>
        public double RoundingMaxDisplacement { get; set; } = 1e-5;

        /// <summary>Optional deterministic Policy R2 candidate cap forwarded to <see cref="ExactMeshPartition.MaxRoundingCandidatesPerVertex"/> (<c>0</c> = unlimited).</summary>
        public int MaxRoundingCandidatesPerVertex { get; set; } = 0;

        /// <summary>Optional cancellation token observed during offset generation, arrangement, classification, and rounding.</summary>
        public CancellationToken Cancellation { get; set; }

        /// <summary>Status of the last <see cref="Compute"/> call (initially <see cref="ToleranceBandStatus.NotComputed"/>).</summary>
        public ToleranceBandStatus Status { get; private set; } = ToleranceBandStatus.NotComputed;

        /// <summary>Human-readable error message when <see cref="Status"/> is not <see cref="ToleranceBandStatus.Success"/> (or when rounding failed in non-strict mode).</summary>
        public string Error { get; private set; }

        /// <summary>True when <see cref="ExactMeshPartition.RoundingClean"/> succeeded with zero remaining rounding defects.</summary>
        public bool RoundingClean { get; private set; }

        /// <summary>
        /// Upper bound on world-space vertex displacement applied by safe rounding when mapping the exact unrounded
        /// partition cells to IEEE-754 <c>double</c> coordinates (forwarded from <see cref="ExactMeshPartition"/>; <c>0</c> on failure or before computation).
        /// </summary>
        public double MaxRoundingBound { get; private set; }

        /// <summary>
        /// Rounded <c>double</c>-coordinate mesh of the guaranteed-inside region (<c>Mat = 1</c>); closed and 2-manifold
        /// when <see cref="RoundingClean"/> is <c>true</c>, with vertices within <see cref="MaxRoundingBound"/> of the
        /// exact unrounded region; empty mesh when the certain core is empty; null on failure.
        /// </summary>
        public DMesh3 CertainMesh { get; private set; }

        /// <summary>
        /// Rounded <c>double</c>-coordinate mesh of the guaranteed-superset possible region (<c>Mat in {1, 2}</c>); closed
        /// and 2-manifold when <see cref="RoundingClean"/> is <c>true</c>, with vertices within <see cref="MaxRoundingBound"/>
        /// of the exact unrounded region; empty mesh when the possible solid is empty; null on failure.
        /// </summary>
        public DMesh3 PossibleMesh { get; private set; }

        /// <summary>
        /// Rounded <c>double</c>-coordinate mesh of the tolerance uncertainty shell (<c>Mat = 2</c>); closed and 2-manifold
        /// when <see cref="RoundingClean"/> is <c>true</c>, with vertices within <see cref="MaxRoundingBound"/> of the
        /// exact unrounded region; empty mesh when there is no uncertainty; null on failure.
        /// </summary>
        public DMesh3 UncertainBandMesh { get; private set; }

        /// <summary>Underlying conformal non-manifold complex from <see cref="ExactMeshPartition"/> (null on failure).</summary>
        public NTMesh3 Complex { get; private set; }

        /// <summary>Certified outward-rounded volume enclosure of the exact unrounded <c>Certain</c> region (not the rounded <see cref="CertainMesh"/>).</summary>
        public MaterialVolumeInterval CertainVolume { get; private set; }

        /// <summary>Certified outward-rounded volume enclosure of the exact unrounded <c>Uncertain</c> region (not the rounded <see cref="UncertainBandMesh"/>).</summary>
        public MaterialVolumeInterval UncertainVolume { get; private set; }

        /// <summary>Certified outward-rounded volume enclosure of the exact unrounded <c>Possible</c> region (<c>CertainVolume + UncertainVolume</c> via <c>ExactInterval.AddNonNegative</c>; not the rounded <see cref="PossibleMesh"/>).</summary>
        public MaterialVolumeInterval PossibleVolume { get; private set; }

        /// <summary>Certified outward-rounded volume interval <c>[CertainVolume.Lo, PossibleVolume.Hi]</c> enclosing the exact unrounded <c>Vol(F(S_1, ..., S_N))</c> for every admissible realization.</summary>
        public MaterialVolumeInterval VolumeInterval { get; private set; }

        /// <summary>Diagnostic counts from the last <see cref="Compute"/> call (including <c>"kleene_fallback_cells"</c>, <c>"envelope_violation_cells"</c>, <c>"max_simultaneous_uncertain"</c>, <c>"material_cache_hits"</c>).</summary>
        public Dictionary<string, long> Counts { get; private set; } = new Dictionary<string, long>();

        /// <summary>Phase wall times in milliseconds from the last <see cref="Compute"/> call (<c>"offset_ms"</c>, <c>"partition_ms"</c>, <c>"extract_ms"</c>, <c>"total_ms"</c>).</summary>
        public Dictionary<string, long> PhaseMilliseconds { get; private set; } = new Dictionary<string, long>();

        /// <summary>Creates a tolerance-band boolean evaluator over <paramref name="solids"/> and algebraic expression <paramref name="expression"/>.</summary>
        public ToleranceBandBoolean(IReadOnlyList<ToleranceSolid> solids, ToleranceBooleanExpr expression)
        {
            if (solids != null) {
                var list = new List<ToleranceSolid>(solids.Count);
                for (int i = 0; i < solids.Count; ++i)
                    list.Add(solids[i]);
                Solids = list;
            }
            Expression = expression;
        }

        /// <summary>Creates a tolerance-band boolean evaluator over <paramref name="solids"/> and an arbitrary concrete boolean <paramref name="predicate"/>.</summary>
        public ToleranceBandBoolean(IReadOnlyList<ToleranceSolid> solids, Func<bool[], bool> predicate)
            : this(solids, predicate != null ? ToleranceBooleanExpr.Custom(predicate) : null)
        {
        }

        /// <summary>Convenience constructor for a binary boolean operation (<see cref="ExactMeshBoolean.Operations"/>) on two tolerance solids.</summary>
        public ToleranceBandBoolean(ToleranceSolid a, ToleranceSolid b, ExactMeshBoolean.Operations operation)
            : this(new[] { a, b }, BuildBinaryExpr(operation))
        {
        }

        static ToleranceBooleanExpr BuildBinaryExpr(ExactMeshBoolean.Operations op)
        {
            ToleranceBooleanExpr a = ToleranceBooleanExpr.Input(0);
            ToleranceBooleanExpr b = ToleranceBooleanExpr.Input(1);
            if (op == ExactMeshBoolean.Operations.Union) return ToleranceBooleanExpr.Union(a, b);
            if (op == ExactMeshBoolean.Operations.Intersection) return ToleranceBooleanExpr.Intersection(a, b);
            if (op == ExactMeshBoolean.Operations.Difference) return ToleranceBooleanExpr.Difference(a, b);
            return null;
        }

        void reset_state()
        {
            Status = ToleranceBandStatus.NotComputed;
            Error = null;
            RoundingClean = false;
            MaxRoundingBound = 0.0;
            CertainMesh = null;
            PossibleMesh = null;
            UncertainBandMesh = null;
            Complex = null;
            CertainVolume = new MaterialVolumeInterval(0.0, 0.0);
            UncertainVolume = new MaterialVolumeInterval(0.0, 0.0);
            PossibleVolume = new MaterialVolumeInterval(0.0, 0.0);
            VolumeInterval = new MaterialVolumeInterval(0.0, 0.0);
            Counts = new Dictionary<string, long>();
            PhaseMilliseconds = new Dictionary<string, long>();
        }

        bool fail(ToleranceBandStatus status, string message, Stopwatch totalSw = null)
        {
            Status = status;
            Error = message;
            RoundingClean = false;
            MaxRoundingBound = 0.0;
            CertainMesh = null;
            PossibleMesh = null;
            UncertainBandMesh = null;
            Complex = null;
            CertainVolume = new MaterialVolumeInterval(0.0, 0.0);
            UncertainVolume = new MaterialVolumeInterval(0.0, 0.0);
            PossibleVolume = new MaterialVolumeInterval(0.0, 0.0);
            VolumeInterval = new MaterialVolumeInterval(0.0, 0.0);
            if (totalSw != null)
                PhaseMilliseconds["total_ms"] = totalSw.ElapsedMilliseconds;
            return false;
        }

        internal static ToleranceBandStatus MapOffsetStatus(MeshMiteredOffset.OffsetStatus status)
        {
            switch (status) {
                case MeshMiteredOffset.OffsetStatus.Success:
                case MeshMiteredOffset.OffsetStatus.Empty:
                    return ToleranceBandStatus.Success;
                case MeshMiteredOffset.OffsetStatus.NotClosed:
                    return ToleranceBandStatus.OpenInput;
                case MeshMiteredOffset.OffsetStatus.InsideOut:
                    return ToleranceBandStatus.InconsistentOrientation;
                case MeshMiteredOffset.OffsetStatus.InvalidInput:
                case MeshMiteredOffset.OffsetStatus.InvalidParameters:
                    return ToleranceBandStatus.InvalidInput;
                case MeshMiteredOffset.OffsetStatus.BudgetExceeded:
                    return ToleranceBandStatus.BudgetExceeded;
                case MeshMiteredOffset.OffsetStatus.Cancelled:
                    return ToleranceBandStatus.Cancelled;
                default:
                    return ToleranceBandStatus.OffsetFailed;
            }
        }

        static ToleranceBandStatus MapPartitionStatus(PartitionStatus status)
        {
            switch (status) {
                case PartitionStatus.Success: return ToleranceBandStatus.Success;
                case PartitionStatus.InvalidInput: return ToleranceBandStatus.InvalidInput;
                case PartitionStatus.OpenInput: return ToleranceBandStatus.OpenInput;
                case PartitionStatus.RoundingNotClean: return ToleranceBandStatus.RoundingNotClean;
                case PartitionStatus.BudgetExceeded: return ToleranceBandStatus.BudgetExceeded;
                case PartitionStatus.Cancelled: return ToleranceBandStatus.Cancelled;
                case PartitionStatus.InconsistentOrientation: return ToleranceBandStatus.InconsistentOrientation;
                case PartitionStatus.SelfIntersectingInconsistent: return ToleranceBandStatus.SelfIntersectingInconsistent;
                default: return ToleranceBandStatus.InvalidInput;
            }
        }

        /// <summary>
        /// Evaluates the tolerance-band boolean operation. Safe to call repeatedly on the same instance.
        /// Returns <c>true</c> iff <see cref="Status"/> is <see cref="ToleranceBandStatus.Success"/>.
        /// </summary>
        public bool Compute()
        {
            var totalSw = Stopwatch.StartNew();
            reset_state();

            if (Cancellation.IsCancellationRequested)
                return fail(ToleranceBandStatus.Cancelled, "cancelled", totalSw);

            if (Solids == null || Solids.Count == 0)
                return fail(ToleranceBandStatus.InvalidInput, "Solids must be non-null and non-empty", totalSw);

            if (Expression == null)
                return fail(ToleranceBandStatus.InvalidInput, "Expression must be non-null", totalSw);

            if (EvaluationMode != ToleranceEvaluationMode.Supervaluation && EvaluationMode != ToleranceEvaluationMode.Kleene3)
                return fail(ToleranceBandStatus.InvalidInput, "EvaluationMode is not a defined value", totalSw);

            if (MaxSupervaluationUncertainInputs < 0 || MaxSupervaluationUncertainInputs > 20)
                return fail(ToleranceBandStatus.InvalidInput, "MaxSupervaluationUncertainInputs must be in [0, 20]", totalSw);

            if (MaxSupervaluationEvaluations < 0)
                return fail(ToleranceBandStatus.InvalidInput, "MaxSupervaluationEvaluations must not be negative", totalSw);

            if (MaxTotalExpressionNodeVisits < 1)
                return fail(ToleranceBandStatus.InvalidInput, "MaxTotalExpressionNodeVisits must be at least 1", totalSw);

            if (MaxPieces < 0)
                return fail(ToleranceBandStatus.InvalidInput, "MaxPieces must not be negative", totalSw);

            if (!MathUtil.IsFinite(RoundingMaxDisplacement) || RoundingMaxDisplacement < 0.0)
                return fail(ToleranceBandStatus.InvalidInput, "RoundingMaxDisplacement must be finite and non-negative", totalSw);

            if (MaxRoundingCandidatesPerVertex < 0)
                return fail(ToleranceBandStatus.InvalidInput, "MaxRoundingCandidatesPerVertex must not be negative", totalSw);

            int nSolids = Solids.Count;
            for (int i = 0; i < nSolids; ++i) {
                if (Solids[i] == null)
                    return fail(ToleranceBandStatus.InvalidInput, string.Format(CultureInfo.InvariantCulture, "Solids[{0}] is null", i), totalSw);
            }

            // Check AST tree-walk size (memoized per node object) before walking Expression so DAG-doubling
            // expressions cannot cause exponential work in EvalConcrete / EvalKleene.
            long exprTreeWalkSize = Expression.ComputeTreeWalkSize(
                new Dictionary<ToleranceBooleanExpr, long>(), MaxExpressionTreeWalkSize + 1);
            if (exprTreeWalkSize > MaxExpressionTreeWalkSize) {
                return fail(ToleranceBandStatus.InvalidInput,
                    string.Format(CultureInfo.InvariantCulture,
                        "Expression tree walk size exceeds maximum supported limit ({0} nodes)", MaxExpressionTreeWalkSize),
                    totalSw);
            }

            // Validate referenced input indices and check that void (all false) maps to false (bounded solid).
            var refSet = new HashSet<int>();
            bool referencesAll = Expression.CollectReferencedInputs(refSet);
            if (referencesAll) {
                for (int i = 0; i < nSolids; ++i)
                    refSet.Add(i);
            }
            var isReferenced = new bool[nSolids];
            bool hasInvalidIdx = false;
            int minInvalidIdx = 0;
            foreach (int idx in refSet) {
                if (idx < 0 || idx >= nSolids) {
                    if (!hasInvalidIdx || idx < minInvalidIdx) {
                        minInvalidIdx = idx;
                        hasInvalidIdx = true;
                    }
                } else {
                    isReferenced[idx] = true;
                }
            }
            if (hasInvalidIdx) {
                return fail(ToleranceBandStatus.InvalidInput,
                    string.Format(CultureInfo.InvariantCulture, "Expression references out-of-range solid index {0} (count {1})", minInvalidIdx, nSolids),
                    totalSw);
            }

            var refIndicesList = new List<int>(nSolids);
            for (int i = 0; i < nSolids; ++i) {
                if (isReferenced[i])
                    refIndicesList.Add(i);
            }
            int[] refIndices = refIndicesList.ToArray();

            var voidConcrete = new bool[nSolids];
            if (Expression.EvalConcrete(voidConcrete))
                return fail(ToleranceBandStatus.InvalidInput, "Boolean expression must evaluate to false when all inputs are false (void must remain exterior)", totalSw);

            var voidKleene = new ToleranceTruthValue[nSolids];
            if (Expression.EvalKleene(voidKleene) != ToleranceTruthValue.False)
                return fail(ToleranceBandStatus.InvalidInput, "Boolean expression must evaluate to False under Kleene K_3 on void", totalSw);

            // Phase 1: Resolve envelopes (zero offset timing for caller-supplied / exact-datum solids; MeshMiteredOffset for FromNominal solids).
            var offsetSw = new Stopwatch();
            long offsetSolidsCount = 0;
            var meshes = new List<DMesh3>(2 * nSolids);
            var inIdx = new int[nSolids];
            var outIdx = new int[nSolids];
            long totalInputTris = 0;

            for (int i = 0; i < nSolids; ++i) {
                if (Cancellation.IsCancellationRequested) {
                    PhaseMilliseconds["offset_ms"] = offsetSw.ElapsedMilliseconds;
                    return fail(ToleranceBandStatus.Cancelled, "cancelled", totalSw);
                }

                ToleranceSolid s = Solids[i];
                if (s.Mode == ToleranceSolidMode.ExactDatum) {
                    DMesh3 m = s.Outer ?? s.Nominal;
                    if (m == null || m.TriangleCount == 0) {
                        PhaseMilliseconds["offset_ms"] = offsetSw.ElapsedMilliseconds;
                        return fail(ToleranceBandStatus.InvalidInput,
                            string.Format(CultureInfo.InvariantCulture, "Solids[{0}] mesh is null or empty", i), totalSw);
                    }
                    int idx = meshes.Count;
                    meshes.Add(m);
                    totalInputTris += m.TriangleCount;
                    inIdx[i] = idx;
                    outIdx[i] = idx;
                } else if (s.Mode == ToleranceSolidMode.ExplicitEnvelopes) {
                    if (s.Outer == null || s.Outer.TriangleCount == 0) {
                        PhaseMilliseconds["offset_ms"] = offsetSw.ElapsedMilliseconds;
                        return fail(ToleranceBandStatus.InvalidInput,
                            string.Format(CultureInfo.InvariantCulture, "Solids[{0}].Outer is null or empty", i), totalSw);
                    }
                    if (s.Inner != null && s.Inner.TriangleCount == 0) {
                        PhaseMilliseconds["offset_ms"] = offsetSw.ElapsedMilliseconds;
                        return fail(ToleranceBandStatus.InvalidInput,
                            string.Format(CultureInfo.InvariantCulture, "Solids[{0}].Inner is empty (pass null for an empty inner core)", i), totalSw);
                    }
                    if (s.Inner != null) {
                        inIdx[i] = meshes.Count;
                        meshes.Add(s.Inner);
                        totalInputTris += s.Inner.TriangleCount;
                    } else {
                        inIdx[i] = -1;
                    }
                    outIdx[i] = meshes.Count;
                    meshes.Add(s.Outer);
                    totalInputTris += s.Outer.TriangleCount;
                } else {
                    offsetSolidsCount++;
                    ToleranceSolid built;
                    ToleranceBandStatus buildStatus;
                    string buildErr;
                    offsetSw.Start();
                    bool builtOk = ToleranceSolid.TryBuildMiteredEnvelopes(
                        s.Nominal, s.Tolerance, out built, out buildStatus, out buildErr,
                        s.MiterLimit, SafeRounding, MaxPieces, Cancellation);
                    offsetSw.Stop();
                    if (!builtOk) {
                        PhaseMilliseconds["offset_ms"] = offsetSw.ElapsedMilliseconds;
                        return fail(buildStatus,
                            string.Format(CultureInfo.InvariantCulture, "Solids[{0}]: {1}", i, buildErr), totalSw);
                    }
                    if (built.Mode == ToleranceSolidMode.ExactDatum) {
                        int idx = meshes.Count;
                        meshes.Add(built.Outer);
                        totalInputTris += built.Outer.TriangleCount;
                        inIdx[i] = idx;
                        outIdx[i] = idx;
                    } else {
                        if (built.Inner != null) {
                            inIdx[i] = meshes.Count;
                            meshes.Add(built.Inner);
                            totalInputTris += built.Inner.TriangleCount;
                        } else {
                            inIdx[i] = -1;
                        }
                        outIdx[i] = meshes.Count;
                        meshes.Add(built.Outer);
                        totalInputTris += built.Outer.TriangleCount;
                    }
                }
            }
            PhaseMilliseconds["offset_ms"] = offsetSw.ElapsedMilliseconds;

            // Phase 2: Single-pass ExactMeshPartition with memoized 3-valued Supervaluation / Kleene K_3 MaterialOf callback.
            // ExactMeshPartition invokes MaterialOf serially per representative piece-side (front/back), so the
            // per-call scratch buffers, cell-state memoization cache, and counters below are strictly single-threaded.
            long materialEvals = 0;
            long materialCacheHits = 0;
            long supervalEvals = 0;
            long supervalNodeVisits = 0;
            long totalNodeVisits = 2L * exprTreeWalkSize; // accounts for the two void validation walks above
            long kleeneFallbackEvals = 0;
            long envelopeViolationEvals = 0;
            int firstViolatingSolid = -1;
            int firstInsideOutSolid = -1;
            bool insideOutDetected = false;
            bool cancelledInCallback = false;
            bool nodeVisitBudgetExceeded = false;
            int maxSimultaneousUncertain = 0;

            var kStates = new ToleranceTruthValue[nSolids];
            var bStates = new bool[nSolids];
            var uncList = new int[nSolids];
            var evalFrames = new Stack<ToleranceBooleanExpr.EvalFrame>();
            var evalBoolVals = new Stack<bool>();
            var evalKleeneVals = new Stack<ToleranceTruthValue>();
            int svCap = MaxSupervaluationUncertainInputs;
            long maxSvEvals = MaxSupervaluationEvaluations;
            long maxTotalNodeVisits = MaxTotalExpressionNodeVisits;
            long maxSvNodeVisits = Math.Max(1L, maxTotalNodeVisits / 2L);
            ToleranceEvaluationMode evalMode = EvaluationMode;
            ToleranceBooleanExpr expr = Expression;
            bool refuseInsideOut = Orientation == ExactMeshBoolean.OrientationModes.Refuse;
            CancellationToken cancelToken = Cancellation;
            bool voidCheckPending = true;

            bool usePackedCache = refIndices.Length <= 32;
            Dictionary<ulong, int> packedCache = usePackedCache ? new Dictionary<ulong, int>() : null;
            Dictionary<byte[], int> wideCache = usePackedCache ? null : new Dictionary<byte[], int>(ByteArrayEqualityComparer.Instance);
            byte[] wideKeyBuf = usePackedCache ? null : new byte[refIndices.Length];

            Func<int[], int> materialOf = (int[] w) => {
                // ExactMeshPartition calls MaterialOf once on the all-zero vector up front to verify void -> 0.
                if (voidCheckPending) {
                    bool allZero = true;
                    for (int k = 0; k < w.Length; ++k) {
                        if (w[k] != 0) { allZero = false; break; }
                    }
                    if (allZero) {
                        voidCheckPending = false;
                        return MaterialDefiniteOut;
                    }
                    voidCheckPending = false;
                }

                if (cancelledInCallback || cancelToken.IsCancellationRequested) {
                    cancelledInCallback = true;
                    return MaterialDefiniteOut;
                }
                if (nodeVisitBudgetExceeded)
                    return MaterialDefiniteOut;

                materialEvals++;
                int uncCount = 0;
                bool evalHasViolation = false;

                for (int i = 0; i < nSolids; ++i) {
                    int wIn = inIdx[i] >= 0 ? w[inIdx[i]] : 0;
                    int wOut = w[outIdx[i]];
                    if (refuseInsideOut && (wIn < 0 || wOut < 0)) {
                        insideOutDetected = true;
                        if (firstInsideOutSolid < 0)
                            firstInsideOutSolid = i;
                    }
                    bool insideIn = wIn > 0;
                    bool insideOut = wOut > 0;
                    if (insideIn && !insideOut) {
                        evalHasViolation = true;
                        if (firstViolatingSolid < 0)
                            firstViolatingSolid = i;
                        kStates[i] = ToleranceTruthValue.Uncertain;
                        bStates[i] = false;
                        if (isReferenced[i])
                            uncList[uncCount++] = i;
                    } else if (insideIn) {
                        kStates[i] = ToleranceTruthValue.True;
                        bStates[i] = true;
                    } else if (!insideOut) {
                        kStates[i] = ToleranceTruthValue.False;
                        bStates[i] = false;
                    } else {
                        kStates[i] = ToleranceTruthValue.Uncertain;
                        bStates[i] = false;
                        if (isReferenced[i])
                            uncList[uncCount++] = i;
                    }
                }

                if (evalHasViolation)
                    envelopeViolationEvals++;
                if (uncCount > maxSimultaneousUncertain)
                    maxSimultaneousUncertain = uncCount;

                // Memoize by the 3-valued state vector of referenced inputs: many arrangement piece-sides share
                // the same cell state vector, avoiding redundant 2^|U| enumerations.
                ulong packedKey = 0;
                if (usePackedCache) {
                    for (int r = 0; r < refIndices.Length; ++r)
                        packedKey |= ((ulong)(byte)kStates[refIndices[r]]) << (2 * r);
                    int cached;
                    if (packedCache.TryGetValue(packedKey, out cached)) {
                        materialCacheHits++;
                        return cached;
                    }
                } else {
                    for (int r = 0; r < refIndices.Length; ++r)
                        wideKeyBuf[r] = (byte)kStates[refIndices[r]];
                    int cached;
                    if (wideCache.TryGetValue(wideKeyBuf, out cached)) {
                        materialCacheHits++;
                        return cached;
                    }
                }

                ToleranceTruthValue res;
                if (uncCount == 0) {
                    if (totalNodeVisits > maxTotalNodeVisits - exprTreeWalkSize) {
                        nodeVisitBudgetExceeded = true;
                        return MaterialDefiniteOut;
                    }
                    totalNodeVisits += exprTreeWalkSize;
                    res = expr.EvalConcreteIterative(bStates, evalFrames, evalBoolVals)
                        ? ToleranceTruthValue.True
                        : ToleranceTruthValue.False;
                } else {
                    if (totalNodeVisits > maxTotalNodeVisits - exprTreeWalkSize) {
                        nodeVisitBudgetExceeded = true;
                        return MaterialDefiniteOut;
                    }
                    totalNodeVisits += exprTreeWalkSize;
                    // Sound Kleene K_3 pre-check: whenever K_3 is already definite (True or False), every concrete
                    // assignment in 2^|U| agrees, so full enumeration is unnecessary.
                    ToleranceTruthValue kRes = expr.EvalKleeneIterative(kStates, evalFrames, evalKleeneVals);
                    if (evalMode == ToleranceEvaluationMode.Kleene3 || kRes != ToleranceTruthValue.Uncertain) {
                        res = kRes;
                    } else if (uncCount > svCap ||
                               (maxSvEvals > 0 && supervalEvals >= maxSvEvals) ||
                               supervalNodeVisits > maxSvNodeVisits - exprTreeWalkSize ||
                               totalNodeVisits > maxTotalNodeVisits - exprTreeWalkSize) {
                        kleeneFallbackEvals++;
                        res = kRes;
                    } else {
                        bool sawTrue = false, sawFalse = false;
                        bool budgetHit = false;
                        int combos = 1 << uncCount;

                        // Probe the two extreme corners (all-false = 0, all-true = combos - 1) first so any monotone
                        // expression witnessing both outcomes exits in 2 evaluations instead of 2^|U|.
                        for (int corner = 0; corner < 2; ++corner) {
                            int mask = corner == 0 ? 0 : (combos - 1);
                            if ((maxSvEvals > 0 && supervalEvals >= maxSvEvals) ||
                                supervalNodeVisits > maxSvNodeVisits - exprTreeWalkSize ||
                                totalNodeVisits > maxTotalNodeVisits - exprTreeWalkSize) {
                                budgetHit = true;
                                break;
                            }
                            for (int u = 0; u < uncCount; ++u)
                                bStates[uncList[u]] = ((mask >> u) & 1) != 0;
                            supervalEvals++;
                            supervalNodeVisits += exprTreeWalkSize;
                            totalNodeVisits += exprTreeWalkSize;
                            if (expr.EvalConcreteIterative(bStates, evalFrames, evalBoolVals))
                                sawTrue = true;
                            else
                                sawFalse = true;
                        }

                        if (!budgetHit && !(sawTrue && sawFalse)) {
                            for (int mask = 1; mask < combos - 1; ++mask) {
                                if ((mask & 4095) == 0 && cancelToken.IsCancellationRequested) {
                                    cancelledInCallback = true;
                                    return MaterialDefiniteOut;
                                }
                                if ((maxSvEvals > 0 && supervalEvals >= maxSvEvals) ||
                                    supervalNodeVisits > maxSvNodeVisits - exprTreeWalkSize ||
                                    totalNodeVisits > maxTotalNodeVisits - exprTreeWalkSize) {
                                    budgetHit = true;
                                    break;
                                }
                                for (int u = 0; u < uncCount; ++u)
                                    bStates[uncList[u]] = ((mask >> u) & 1) != 0;
                                supervalEvals++;
                                supervalNodeVisits += exprTreeWalkSize;
                                totalNodeVisits += exprTreeWalkSize;
                                if (expr.EvalConcreteIterative(bStates, evalFrames, evalBoolVals))
                                    sawTrue = true;
                                else
                                    sawFalse = true;
                                if (sawTrue && sawFalse)
                                    break;
                            }
                        }

                        if (budgetHit) {
                            kleeneFallbackEvals++;
                            res = kRes;
                        } else {
                            res = (sawTrue && sawFalse)
                                ? ToleranceTruthValue.Uncertain
                                : (sawTrue ? ToleranceTruthValue.True : ToleranceTruthValue.False);
                        }
                    }
                }

                int mat = (res == ToleranceTruthValue.True)
                    ? MaterialCertain
                    : (res == ToleranceTruthValue.Uncertain ? MaterialUncertain : MaterialDefiniteOut);

                if (usePackedCache) {
                    packedCache[packedKey] = mat;
                } else {
                    var keyCopy = new byte[wideKeyBuf.Length];
                    Array.Copy(wideKeyBuf, keyCopy, wideKeyBuf.Length);
                    wideCache[keyCopy] = mat;
                }
                return mat;
            };

            var partSw = Stopwatch.StartNew();
            var part = new ExactMeshPartition(meshes) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = materialOf,
                Orientation = Orientation,
                MaxPieces = MaxPieces,
                SimplifyFlatRegions = SimplifyFlatRegions,
                SafeRounding = SafeRounding,
                StrictRounding = StrictRounding,
                AbsorbThinCells = AbsorbThinCells,
                RoundingMaxDisplacement = RoundingMaxDisplacement,
                MaxRoundingCandidatesPerVertex = MaxRoundingCandidatesPerVertex,
                Cancellation = Cancellation
            };
            bool okPart = part.Compute();
            partSw.Stop();
            PhaseMilliseconds["partition_ms"] = partSw.ElapsedMilliseconds;
            if (part.PhaseMilliseconds != null) {
                foreach (var kv in part.PhaseMilliseconds)
                    PhaseMilliseconds["partition_" + kv.Key] = kv.Value;
            }

            Counts["solids"] = nSolids;
            Counts["offset_solids"] = offsetSolidsCount;
            Counts["input_meshes"] = meshes.Count;
            Counts["input_triangles"] = totalInputTris;
            Counts["material_evals"] = materialEvals;
            Counts["material_cache_hits"] = materialCacheHits;
            Counts["material_cache_entries"] = usePackedCache ? packedCache.Count : wideCache.Count;
            Counts["expression_tree_nodes"] = exprTreeWalkSize;
            Counts["supervaluation_evals"] = supervalEvals;
            Counts["supervaluation_node_visits"] = supervalEvals * exprTreeWalkSize;
            Counts["total_expression_node_visits"] = totalNodeVisits;
            Counts["max_simultaneous_uncertain"] = maxSimultaneousUncertain;
            Counts["kleene_fallback_cells"] = kleeneFallbackEvals;
            Counts["envelope_violation_cells"] = envelopeViolationEvals;
            Counts["absorbed_cells"] = part.AbsorbedCells != null ? part.AbsorbedCells.Count : 0;
            if (part.Counts != null) {
                foreach (var kv in part.Counts)
                    Counts["partition_" + kv.Key] = kv.Value;
            }

            if (cancelledInCallback || Cancellation.IsCancellationRequested)
                return fail(ToleranceBandStatus.Cancelled, "cancelled", totalSw);

            if (nodeVisitBudgetExceeded) {
                return fail(ToleranceBandStatus.BudgetExceeded,
                    string.Format(CultureInfo.InvariantCulture,
                        "Total expression AST node visits exceeded maximum budget ({0})", maxTotalNodeVisits),
                    totalSw);
            }

            if (refuseInsideOut && insideOutDetected) {
                return fail(ToleranceBandStatus.InconsistentOrientation,
                    string.Format(CultureInfo.InvariantCulture,
                        "Solids[{0}] contains an inside-out closed shell (negative exact winding)", firstInsideOutSolid),
                    totalSw);
            }

            // Check envelope containment violation before trusting partition outputs.
            if (VerifyEnvelopeContainment && envelopeViolationEvals > 0) {
                return fail(ToleranceBandStatus.EnvelopeViolation,
                    string.Format(CultureInfo.InvariantCulture,
                        "Envelope containment violated on Solids[{0}]: Inner extends outside Outer in {1} arrangement piece-side evaluation(s)",
                        firstViolatingSolid, envelopeViolationEvals),
                    totalSw);
            }

            if (!okPart)
                return fail(MapPartitionStatus(part.Status), part.Error, totalSw);

            // Phase 3: Compute certified outward-rounded volume enclosures via ExactInterval.AddNonNegative.
            MaterialVolumeInterval certVol = new MaterialVolumeInterval(0.0, 0.0);
            MaterialVolumeInterval uncVol = new MaterialVolumeInterval(0.0, 0.0);
            if (part.ExactMaterialVolumes != null) {
                MaterialVolumeInterval v;
                if (part.ExactMaterialVolumes.TryGetValue(MaterialCertain, out v))
                    certVol = v;
                if (part.ExactMaterialVolumes.TryGetValue(MaterialUncertain, out v))
                    uncVol = v;
            }

            MaterialVolumeInterval possVol = AddVolumeIntervalsOutward(certVol, uncVol);
            MaterialVolumeInterval enclosingVol = new MaterialVolumeInterval(certVol.Lo, possVol.Hi);

            // Phase 4: Extract strictly closed 2-manifold meshes (Certain, UncertainBand, Possible) from the single complex.
            var extractSw = Stopwatch.StartNew();
            DMesh3 certMesh = part.ExtractMaterial(MaterialCertain);
            DMesh3 uncMesh = part.ExtractMaterial(MaterialUncertain);
            DMesh3 possMesh = ExtractPossibleMesh(part);
            extractSw.Stop();
            PhaseMilliseconds["extract_ms"] = extractSw.ElapsedMilliseconds;

            Counts["certain_triangles"] = certMesh.TriangleCount;
            Counts["uncertain_triangles"] = uncMesh.TriangleCount;
            Counts["possible_triangles"] = possMesh.TriangleCount;

            CertainMesh = certMesh;
            UncertainBandMesh = uncMesh;
            PossibleMesh = possMesh;
            Complex = part.Complex;
            CertainVolume = certVol;
            UncertainVolume = uncVol;
            PossibleVolume = possVol;
            VolumeInterval = enclosingVol;
            RoundingClean = part.RoundingClean;
            MaxRoundingBound = part.MaxRoundingBound;
            Error = part.Error;
            Status = ToleranceBandStatus.Success;
            PhaseMilliseconds["total_ms"] = totalSw.ElapsedMilliseconds;
            return true;
        }

        sealed class ByteArrayEqualityComparer : IEqualityComparer<byte[]>
        {
            public static readonly ByteArrayEqualityComparer Instance = new ByteArrayEqualityComparer();

            public bool Equals(byte[] x, byte[] y)
            {
                if (ReferenceEquals(x, y)) return true;
                if (x == null || y == null || x.Length != y.Length) return false;
                for (int i = 0; i < x.Length; ++i) {
                    if (x[i] != y[i]) return false;
                }
                return true;
            }

            public int GetHashCode(byte[] obj)
            {
                if (obj == null) return 0;
                unchecked {
                    int hash = 17;
                    for (int i = 0; i < obj.Length; ++i)
                        hash = hash * 31 + obj[i];
                    return hash;
                }
            }
        }

        /// <summary>
        /// Certified outward-rounded sum of two non-negative volume enclosures via <see cref="ExactInterval.AddNonNegative"/>
        /// (zero <c>Math.BitIncrement</c>, bit-exact under <c>2^k</c> scaling).
        /// </summary>
        internal static MaterialVolumeInterval AddVolumeIntervalsOutward(MaterialVolumeInterval a, MaterialVolumeInterval b)
        {
            ExactInterval sum = ExactInterval.AddNonNegative(new ExactInterval(a.Lo, a.Hi), new ExactInterval(b.Lo, b.Hi));
            return new MaterialVolumeInterval(sum.Lo, sum.Hi);
        }

        /// <summary>
        /// Extracts a strictly 2-manifold closed <see cref="DMesh3"/> for <c>Possible = Certain U UncertainBand</c>
        /// directly from <see cref="ExactMeshPartition.Complex"/> (triangles with <c>FrontMaterial == 0</c> and
        /// <c>BackMaterial in {1, 2}</c>), resolving self-contact edges via exact radial <see cref="ExactPredicates.Orient3d"/> pairing.
        /// </summary>
        static DMesh3 ExtractPossibleMesh(ExactMeshPartition part)
        {
            var result = new DMesh3();
            if (part.Status != PartitionStatus.Success || part.Complex == null || part.InterfaceMaterials == null)
                return result;

            NTMesh3 complex = part.Complex;
            var matTris = new List<Index3i>();
            int maxCT = complex.MaxTriangleID;
            for (int tid = 0; tid < maxCT; ++tid) {
                if (!complex.IsTriangle(tid)) continue;
                Index2i im = part.InterfaceMaterials[tid];
                // InterfaceMaterials stores (BackMaterial, FrontMaterial) with BackMaterial > FrontMaterial >= 0.
                if (im.b == MaterialDefiniteOut && (im.a == MaterialCertain || im.a == MaterialUncertain))
                    matTris.Add(complex.GetTriangle(tid));
            }
            if (matTris.Count == 0)
                return result;

            int nT = matTris.Count;
            var slotParent = new int[3 * nT];
            for (int i = 0; i < slotParent.Length; ++i)
                slotParent[i] = i;

            long[] edgeKeys;
            int[] edgeTri;
            ExactMeshEdgeGroups.GroupEdges(nT, (t) => matTris[t], out edgeKeys, out edgeTri);

            var nmEdgeUV = new List<Index2i>();
            var nmEdgePairs = new List<List<Index2i>>();
            var groupList = new List<int>();
            for (int g0 = 0, g1; g0 < edgeKeys.Length; g0 = g1) {
                long key = edgeKeys[g0];
                g1 = g0 + 1;
                while (g1 < edgeKeys.Length && edgeKeys[g1] == key) g1++;
                int u = (int)(key >> 32), v = (int)(key & 0xFFFFFFFFL);
                groupList.Clear();
                for (int g = g0; g < g1; ++g)
                    if (groupList.Count == 0 || groupList[groupList.Count - 1] != edgeTri[g])
                        groupList.Add(edgeTri[g]);

                if (groupList.Count == 2) {
                    int ta = groupList[0], tb = groupList[1];
                    if (tri_runs(matTris[ta], u, v) != tri_runs(matTris[tb], u, v)) {
                        uf_union(slotParent, slot_of(matTris[ta], ta, u), slot_of(matTris[tb], tb, u));
                        uf_union(slotParent, slot_of(matTris[ta], ta, v), slot_of(matTris[tb], tb, v));
                    }
                } else if (groupList.Count > 2) {
                    var pairs = new List<Index2i>(groupList.Count / 2);
                    pair_nonmanifold_edge(complex, matTris, groupList, u, v, slotParent, pairs);
                    if (pairs.Count > 1) {
                        nmEdgeUV.Add(new Index2i(u, v));
                        nmEdgePairs.Add(pairs);
                    }
                }
            }

            int[] vids, rootSlot;
            int vertexCount = ExactMeshEdgeGroups.NumberClasses(slotParent, out vids, out rootSlot);
            for (int vid = 0; vid < vertexCount; ++vid) {
                int s0 = rootSlot[vid];
                int cVid = matTris[s0 / 3][s0 % 3];
                result.AppendVertex(complex.GetVertex(cVid));
            }

            var splitAt = new Dictionary<int, int>();
            for (int ni = 0; ni < nmEdgeUV.Count; ++ni) {
                int nmU = nmEdgeUV[ni].a, nmV = nmEdgeUV[ni].b;
                List<Index2i> nmPairs = nmEdgePairs[ni];
                var byVertEdge = new Dictionary<long, List<Index2i>>();
                var groups = new List<List<Index2i>>();
                for (int pi = 0; pi < nmPairs.Count; ++pi) {
                    Index2i pair = nmPairs[pi];
                    int va = vids[slot_of(matTris[pair.a], pair.a, nmU)];
                    int vb = vids[slot_of(matTris[pair.a], pair.a, nmV)];
                    long eKey = ExactMeshArrangement.EdgeKey(va, vb);
                    List<Index2i> grp;
                    if (!byVertEdge.TryGetValue(eKey, out grp)) {
                        byVertEdge[eKey] = grp = new List<Index2i>();
                        groups.Add(grp);
                    }
                    grp.Add(pair);
                }
                for (int gi = 0; gi < groups.Count; ++gi) {
                    var grp = groups[gi];
                    if (grp.Count < 2) continue;
                    Vector3d mid = 0.5 * complex.GetVertex(nmU) + 0.5 * complex.GetVertex(nmV);
                    for (int pi = 0; pi < grp.Count; ++pi) {
                        Index2i pair = grp[pi];
                        int mVid = result.AppendVertex(mid);
                        for (int side = 0; side < 2; ++side) {
                            int t = side == 0 ? pair.a : pair.b;
                            int ku = slot_of(matTris[t], t, nmU) - 3 * t;
                            int kv = slot_of(matTris[t], t, nmV) - 3 * t;
                            int k = ((ku + 1) % 3 == kv) ? ku : kv;
                            splitAt[3 * t + k] = mVid;
                        }
                    }
                }
            }

            var poly = new List<int>(6);
            for (int t = 0; t < nT; ++t) {
                poly.Clear();
                int first = -1;
                for (int k = 0; k < 3; ++k) {
                    poly.Add(vids[3 * t + k]);
                    int mVid;
                    if (splitAt.TryGetValue(3 * t + k, out mVid)) {
                        if (first < 0) first = poly.Count;
                        poly.Add(mVid);
                    }
                }
                if (first < 0) {
                    int tid = result.AppendTriangle(poly[0], poly[1], poly[2]);
                    if (tid < 0) {
                        Index3i mt = matTris[t];
                        int la = result.AppendVertex(complex.GetVertex(mt.a));
                        int lb = result.AppendVertex(complex.GetVertex(mt.b));
                        int lc = result.AppendVertex(complex.GetVertex(mt.c));
                        result.AppendTriangle(la, lb, lc);
                    }
                } else {
                    int pn = poly.Count;
                    for (int j = 1; j + 1 < pn; ++j)
                        result.AppendTriangle(poly[first], poly[(first + j) % pn], poly[(first + j + 1) % pn]);
                }
            }

            return result;
        }

        static bool tri_runs(Index3i t, int u, int v)
        {
            return (t.a == u && t.b == v) || (t.b == u && t.c == v) || (t.c == u && t.a == v);
        }

        static int slot_of(Index3i t, int triIdx, int v)
        {
            if (t.a == v) return 3 * triIdx;
            if (t.b == v) return 3 * triIdx + 1;
            return 3 * triIdx + 2;
        }

        static int uf_find(int[] parent, int x)
        {
            while (parent[x] != x) {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        static void uf_union(int[] parent, int a, int b)
        {
            int ra = uf_find(parent, a);
            int rb = uf_find(parent, b);
            if (ra == rb) return;
            if (ra < rb) parent[rb] = ra;
            else parent[ra] = rb;
        }

        static int compare_vec(Vector3d a, Vector3d b)
        {
            int c = a.x.CompareTo(b.x);
            if (c != 0) return c;
            c = a.y.CompareTo(b.y);
            if (c != 0) return c;
            return a.z.CompareTo(b.z);
        }

        static Vector2d proj_drop_axis(Vector3d p, int axis)
        {
            if (axis == 0) return new Vector2d(p.y, p.z);
            if (axis == 1) return new Vector2d(p.z, p.x);
            return new Vector2d(p.x, p.y);
        }

        static void pair_nonmanifold_edge(NTMesh3 complex, List<Index3i> tris, List<int> list, int u, int v, int[] slotParent, List<Index2i> outPairs)
        {
            Vector3d pu = complex.GetVertex(u), pv = complex.GetVertex(v);
            if (compare_vec(pu, pv) > 0) {
                int tmp = u; u = v; v = tmp;
                Vector3d tv = pu; pu = pv; pv = tv;
            }

            int n = list.Count;
            var opp = new Vector3d[n];
            var dir = new int[n];
            for (int i = 0; i < n; ++i) {
                Index3i t = tris[list[i]];
                int ov = t.a ^ t.b ^ t.c ^ u ^ v;
                opp[i] = complex.GetVertex(ov);
                dir[i] = tri_runs(t, u, v) ? 1 : -1;
            }

            int refIdx = 0;
            int projAxis = 2;
            int refSign2d = 0;
            for (int ri = 0; ri < n && refSign2d == 0; ++ri) {
                for (int ax = 0; ax < 3; ++ax) {
                    int s = ExactPredicates.Orient2d(proj_drop_axis(pu, ax), proj_drop_axis(pv, ax), proj_drop_axis(opp[ri], ax));
                    if (s != 0) {
                        refIdx = ri;
                        projAxis = ax;
                        refSign2d = s;
                        break;
                    }
                }
            }
            Vector2d pu2 = proj_drop_axis(pu, projAxis);
            Vector2d pv2 = proj_drop_axis(pv, projAxis);

            var half = new int[n];
            for (int i = 0; i < n; ++i) {
                if (i == refIdx) {
                    half[i] = 0;
                    continue;
                }
                int o = ExactPredicates.Orient3d(pu, pv, opp[refIdx], opp[i]);
                if (o > 0) half[i] = 1;
                else if (o < 0) half[i] = 3;
                else {
                    int s = ExactPredicates.Orient2d(pu2, pv2, proj_drop_axis(opp[i], projAxis));
                    half[i] = (s * refSign2d >= 0) ? 0 : 2;
                }
            }

            var ord = new int[n];
            for (int i = 0; i < n; ++i) ord[i] = i;
            Array.Sort(ord, (a, b) => {
                int c = half[a].CompareTo(half[b]);
                if (c != 0) return c;
                if ((half[a] & 1) == 1) {
                    int o = ExactPredicates.Orient3d(pu, pv, opp[a], opp[b]);
                    if (o != 0) return -o;
                }
                return list[a].CompareTo(list[b]);
            });

            var used = new bool[n];
            for (int k = 0; k < n; ++k) {
                int idx = ord[k];
                if (dir[idx] <= 0 || used[k]) continue;
                int prev = (k - 1 + n) % n;
                int pIdx = ord[prev];
                if (dir[pIdx] < 0 && !used[prev]) {
                    int ta = list[idx], tb = list[pIdx];
                    uf_union(slotParent, slot_of(tris[ta], ta, u), slot_of(tris[tb], tb, u));
                    uf_union(slotParent, slot_of(tris[ta], ta, v), slot_of(tris[tb], tb, v));
                    outPairs.Add(new Index2i(ta, tb));
                    used[k] = true;
                    used[prev] = true;
                }
            }
        }
    }
}
