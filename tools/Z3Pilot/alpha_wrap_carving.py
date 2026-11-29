"""Local MeshAlphaWrap empty-ball range and parallel round-disjointness proofs.

Checks:
1. EmptyBallRadius normal-line minimization (the branches of the code: R when the segment crosses the facet plane, else
   hypot(R, min(|t0|, |t1|))) and the rescaled FacetCircumcenter fallback: lemma A (the exact numerators and denominator
   are the scaled-form ones times powers of the exponent factors), lemma B (the three branches combine the scaled terms
   with the shifts shift1/shift2 = e + preShift - wExp and ScaleVec(n, ev - eu) to the exact value). Every obligation has a
   mutated rerun (a changed shift, exponent or branch) that must be sat.
2. Parallel carve_rounds_loop conflict-selection soundness (QF_UFLIA): write-write disjointness
   in Phase 4, forward read-after-write disjointness (serial replay lemma, separating Plan.Reads
   from evaluation reads {g.C, g.N} U Plan.Reads), shared-outside carving reachability,
   cavity-boundary closure preventing a later insertion from deleting an earlier carving's
   outside neighbor, and four negative-control mutants proving round_marked(g.C), round_marked(g.N),
   round_mark(g.C) on carvings, and the Plan.Reads check are each required.
   Explicit assumption (not pinned): the evaluation read set of a gate is {g.C, g.N} U Plan.Reads (eval_reads2): the
   evaluate, facet_empty_ball and dual_edge reads of a GateInsert/GateCarve evaluation touch only those cells, and
   PlanInsert's walk reads only cells it adds to Plan.Reads. Reported as `assumptions`.
   Modeling boundary: AssignInsertIds runs serially before Phase 4 and assigns disjoint NewIds
   per insertion; this model verifies disjointness over pre-existing cell IDs.
3. Binary64 guard replays: the constants FastFacetMin/FastFacetMax/FastW2Min are read from the C# source; each replay
   shows a witness at which the unscaled expression overflows/underflows AND the code's fast-path guard (mirrored from
   the pinned FacetCircumcenter / SafeHypot spans) rejects it. They do not execute the scaled arithmetic (the C# tests do).
   Pinned-but-unmodelled spans are pinned for drift detection only. Not pinned and assumed exact: Pow2Exp, ScaleVec (power-of-two scaling), SafeLength, SafePlaneSignedOffset.
"""
import math
import re

import z3

from check_pilot_obligations import ROOT, check_expr, main, report, source_contract

WRAP_SOURCE = 'mesh_ops/MeshAlphaWrap.cs'
WRAP_ANCHORS = [
    ('bool round_marked(int c)', '// body(k) for k in [0, count):',
     '6592a9d5d3054eb4a199e2d2428e615e3a2c7e06ef31e6fc28d8790a5352b0fb'),
    ('for (int k = 0; k < window && gates.Count > 0; ++k)', 'if (roundGates.Count == 0)',
     'f7da262b4cd49426b985eb201756c93c7f4a87cdf895ab10127760dcb7ba34a7'),
    ('bool clash = round_marked(g.C) || round_marked(g.N);', "// (the evaluation's wall time,",
     '787305b7cafdc2a3e569ee51edbc326accdcf4835591da46eb0d43880fa091da'),
    ('void apply_gate(RoundGate g)', '// the gates the serial loop pushes',
     'dc031b18b52838b20f7608e2a96f6e4023d32534b2b07b49d5c509e7d9dda94e'),
    ('const double MinNormal', 'static int Pow2Exp(', 'd4a45623489d5f8023ebfefc22836d75b01eb9932da20c65f8ee5ff21b309aeb'),
    ('static double SafeHypot(', '// Circumcenter offset x = fc - a', 'c74373d4420dafc23c340073c452382a2292a50789bc4a13912af0c28445f2de'),
    ('static bool FacetCircumcenter(', 'static double SafePlaneSignedOffset(', 'cf3682d23d9731c72360bb05b9566e7b504f56a4345c45d4ea0c8661d6e1d9da'),
    ('internal static double EmptyBallRadius(', '/// <summary>', 'ce3471f1c1b13a58c387dbb42ab28dc5973d8ff248c254a81e4b18ce70e0ecd8'),
]
DELAUNAY_SOURCE = 'comp_geom/Delaunay3.cs'
DELAUNAY_ANCHORS = [
    ('var seen = plan.Seen;', 'if (result != InsertResult.Inserted)',
     '1d14b68f44f6f96d3173b1ff5a1014e49421e0a3e3193d136c4cfd4677940071'),
    ('internal void ApplyInsert(InsertPlan plan)', '/// <summary>',
     '29cf6bd012efcd513c594d6a3970643f869fc9ba09871b5b3814a207c7f843ad'),
]


def _abs(x):
    return z3.If(x >= 0, x, -x)


def empty_ball_obligations(timeout_ms, mutation=None, prefix=''):
    """EmptyBallRadius: R if the segment crosses the plane (code: !(min > 0) && !(max < 0)), else hypot(R, min(|t0|, |t1|))."""
    R, t0, t1, t = z3.Reals('R t0 t1 t')
    t_lo = z3.If(t0 <= t1, t0, t1)
    t_hi = z3.If(t0 <= t1, t1, t0)
    crosses = z3.And(z3.Not(t_lo > 0), z3.Not(t_hi < 0))
    if mutation == 'never_crosses':       # drop the early return of the circumradius
        crosses = z3.BoolVal(False)
    near = z3.If(_abs(t0) <= _abs(t1), _abs(t0), _abs(t1))
    far = z3.If(_abs(t0) <= _abs(t1), _abs(t1), _abs(t0))
    t_star_abs = z3.If(crosses, 0, far if mutation == 'far_endpoint' else near)
    phi2 = R * R + t_star_abs * t_star_abs
    seg_premises = [R >= 0, t_lo <= t, t <= t_hi]
    # the point of the segment at distance t_star from the plane: 0 if crossing, else the endpoint nearer to the plane
    # (spec side: independent of the mutation, which only changes the code side phi2)
    crosses_spec = z3.And(z3.Not(t_lo > 0), z3.Not(t_hi < 0))
    t_pt = z3.If(crosses_spec, 0, z3.If(_abs(t0) <= _abs(t1), t0, t1))
    return [
        check_expr(prefix + 'empty_ball_segment_point_with_larger_radius_reachable', seg_premises,
                   z3.And(t_lo > 0, R * R + t * t > phi2), 'sat', timeout_ms, 'QF_NRA'),
        check_expr(prefix + 'empty_ball_can_exceed_any_segment_point_radius', seg_premises,
                   phi2 > R * R + t * t, 'unsat', timeout_ms, 'QF_NRA'),
        check_expr(prefix + 'empty_ball_radius_is_attained_at_a_segment_point',
                   [R >= 0, t0 >= -2**64, t0 <= 2**64, t1 >= -2**64, t1 <= 2**64],
                   z3.Or(t_pt < t_lo, t_pt > t_hi, phi2 != R * R + t_pt * t_pt), 'unsat', timeout_ms, 'QF_NRA'),
        check_expr(prefix + 'one_sided_segment_radius_exceeds_circumradius_reachable',
                   [R >= 0, t_lo > 0, t_lo <= t, t <= t_hi],
                   phi2 > R * R, 'sat', timeout_ms, 'QF_NRA'),
    ]


def _cross(a, b):
    return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]


def _dot(a, b):
    return sum(x * y for x, y in zip(a, b))


def rescaling_obligations(timeout_ms, mutation=None, prefix=''):
    """FacetCircumcenter fallback of the pinned span, over the reals. Eu = 2^eu etc., P = 2^preShift (the halved edges u = u0 / P).

    Lemma A: with us = u / Eu, vs = v / Ev, wn = (us x vs) / Ew: the exact numerator terms |u|^2 (v x w), |v|^2 (w x u) and the
    exact denominator 2 |w|^2 equal Eu^3 Ev^2 Ew n1, Eu^2 Ev^3 Ew n2 and Eu^2 Ev^2 Ew^2 (2 wn2) of the code's n1, n2, denom.
    Lemma B: the three branches of the code (shift1/shift2 with preShift, ScaleVec(n2, ev - eu)) give P times the exact value of the
    halved triangle, which is the exact circumcenter offset of the original triangle.
    """
    us, vs = z3.Reals('us1 us2 us3'), z3.Reals('vs1 vs2 vs3')
    Eu, Ev, Ew, P = z3.Reals('Eu Ev Ew P')
    pos = [Eu > 0, Ev > 0, Ew > 0, P > 0]
    u = [Eu * c for c in us]
    v = [Ev * c for c in vs]
    w = _cross(u, v)
    wn = [c / Ew for c in _cross(us, vs)]
    wn2 = _dot(wn, wn)
    # code side: n1 = us.LengthSquared * vs.Cross(wn), n2 = vs.LengthSquared * wn.Cross(us), denom = 2 * wn2
    n1 = [(_dot(vs, vs) if mutation == 'lemmaA_term1' else _dot(us, us)) * c for c in _cross(vs, wn)]
    n2 = [_dot(vs, vs) * (-c if mutation == 'lemmaA_term2' else c) for c in _cross(wn, us)]
    denom = wn2 if mutation == 'lemmaA_denominator' else 2 * wn2
    T1 = [_dot(u, u) * c for c in _cross(v, w)]
    T2 = [_dot(v, v) * c for c in _cross(w, u)]
    k1, k2, kd = Eu**3 * Ev**2 * Ew, Eu**2 * Ev**3 * Ew, Eu**2 * Ev**2 * Ew**2
    rows = []
    for i, ax in enumerate('xyz'):
        rows.append(check_expr(prefix + f'lemma_A_term1_{ax}', pos, T1[i] != k1 * n1[i],
                               'unsat', timeout_ms, 'QF_NRA'))
    rows.append(check_expr(prefix + 'lemma_A_term2_x', pos, T2[0] != k2 * n2[0], 'unsat', timeout_ms, 'QF_NRA'))
    rows.append(check_expr(prefix + 'lemma_A_denominator', pos,
                           2 * _dot(w, w) != kd * denom, 'unsat', timeout_ms, 'QF_NRA'))
    # lemma B on scalars: t1, t2 stand for a component of n1, n2; den = 2 wn2 > 0
    t1, t2, den = z3.Reals('t1 t2 den')
    pb = pos + [den > 0]
    exact = P * (Eu**3 * Ev**2 * Ew * t1 + Eu**2 * Ev**3 * Ew * t2) / (Eu**2 * Ev**2 * Ew**2 * den)
    s1 = Eu * P / Ew if mutation != 'shift1_without_preshift' else Eu / Ew
    s2 = Ev * P / Ew if mutation != 'shift2_without_preshift' else Ev / Ew
    b1 = s1 * (t1 / den) + s2 * (t2 / den)
    n2_scaled = t2 * (Ev / Eu) if mutation != 'branch2_wrong_direction' else t2 * (Eu / Ev)
    b2 = s1 * ((t1 + n2_scaled) / den)
    n1_scaled = t1 * (Eu / Ev) if mutation != 'branch3_wrong_direction' else t1 * (Ev / Eu)
    b3 = s2 * ((n1_scaled + t2) / den)
    rows += [
        check_expr(prefix + 'lemma_B_branch_separate_shifts', pb, b1 != exact,
                   'unsat', timeout_ms, 'QF_NRA'),
        check_expr(prefix + 'lemma_B_branch_eu_ge_ev', pb, b2 != exact,
                   'unsat', timeout_ms, 'QF_NRA'),
        check_expr(prefix + 'lemma_B_branch_eu_lt_ev', pb, b3 != exact, 'unsat', timeout_ms, 'QF_NRA'),
        check_expr(prefix + 'rescaling_premises_reachable', pb,
                   z3.And(Eu != Ev, t1 != 0, t2 != 0, P != 1), 'sat', timeout_ms, 'QF_NRA'),
    ]
    return rows


def _round_model(drop_gc_check=False, drop_gn_check=False, drop_carve_mark=False, drop_reads_check=False, drop_closure=False):
    CARVE, INSERT, REQUEUE = 0, 1, 2
    k1, k2 = z3.Ints('k1 k2')
    c1, n1, c2, n2, x = z3.Ints('c1 n1 c2 n2 x')
    is_inside = z3.Function('is_inside', z3.IntSort(), z3.BoolSort())
    plan_reads1 = z3.Function('plan_reads1', z3.IntSort(), z3.BoolSort())
    writes1 = z3.Function('writes1', z3.IntSort(), z3.BoolSort())
    cav1 = z3.Function('cav1', z3.IntSort(), z3.BoolSort())
    plan_reads2 = z3.Function('plan_reads2', z3.IntSort(), z3.BoolSort())
    writes2 = z3.Function('writes2', z3.IntSort(), z3.BoolSort())
    cav2 = z3.Function('cav2', z3.IntSort(), z3.BoolSort())
    adj = z3.Function('adj', z3.IntSort(), z3.IntSort(), z3.BoolSort())

    # ASSUMPTION (not pinned, see ASSUMPTIONS): full evaluation read set of gate g: always reads g.C and g.N (if >= 0), plus Plan.Reads for GateInsert.
    def eval_reads2(z):
        return z3.Or(z == c2, z3.And(n2 >= 0, z == n2), z3.And(k2 == INSERT, plan_reads2(z)))

    cells = [x, c1, n1, c2, n2]
    premises = [
        z3.Or(k1 == CARVE, k1 == INSERT, k1 == REQUEUE),
        z3.Or(k2 == CARVE, k2 == INSERT, k2 == REQUEUE),
        c1 >= 0, c2 >= 0,
        is_inside(c1), is_inside(c2),
        z3.Implies(n1 >= 0, z3.Not(is_inside(n1))),
        z3.Implies(n2 >= 0, z3.Not(is_inside(n2))),
        # Phase 1: roundInner guarantees distinct inside cells.
        c1 != c2,
        # Facet adjacency between a gate's inside cell and outside neighbor.
        z3.Implies(n1 >= 0, z3.And(adj(c1, n1), adj(n1, c1))),
        z3.Implies(n2 >= 0, z3.And(adj(c2, n2), adj(n2, c2))),
    ]

    for z in cells:
        premises.extend([
            z3.Implies(k1 == CARVE, z3.And(
                writes1(z) == (z == c1),
                z3.Not(plan_reads1(z)),
                z3.Not(cav1(z)),
            )),
            z3.Implies(k1 == REQUEUE, z3.And(
                z3.Not(writes1(z)),
                z3.Not(plan_reads1(z)),
                z3.Not(cav1(z)),
            )),
            z3.Implies(k1 == INSERT, z3.And(
                z3.Implies(writes1(z), plan_reads1(z)),
                z3.Implies(cav1(z), writes1(z)),
            )),
            z3.Implies(k2 == CARVE, z3.And(
                writes2(z) == (z == c2),
                z3.Not(plan_reads2(z)),
                z3.Not(cav2(z)),
            )),
            z3.Implies(k2 == REQUEUE, z3.And(
                z3.Not(writes2(z)),
                z3.Not(plan_reads2(z)),
                z3.Not(cav2(z)),
            )),
            z3.Implies(k2 == INSERT, z3.And(
                z3.Implies(writes2(z), plan_reads2(z)),
                z3.Implies(cav2(z), writes2(z)),
            )),
        ])

    # Delaunay3.PlanInsert cavity-boundary closure (the `if (n >= 0 && seen.Add(n)) plan.Reads.Add(n);` loop over the
    # neighbors of the cavity cells, pinned by DELAUNAY_ANCHORS[0]): every neighbor of a cavity cell is in plan.Reads.
    for a_cell in () if drop_closure else cells:
        for b_cell in cells:
            premises.append(z3.Implies(z3.And(k1 == INSERT, cav1(a_cell), adj(a_cell, b_cell)), plan_reads1(b_cell)))
            premises.append(z3.Implies(z3.And(k2 == INSERT, cav2(a_cell), adj(a_cell, b_cell)), plan_reads2(b_cell)))

    # Phase 3 marking after g1 is kept (MeshAlphaWrap.cs:1019-1030).
    def marked(z):
        m_ins = z3.And(k1 == INSERT, z3.Or(z == c1, z3.And(n1 >= 0, z == n1), plan_reads1(z)))
        m_carve = z3.BoolVal(False) if drop_carve_mark else z3.And(k1 == CARVE, z == c1)
        return z3.Or(m_ins, m_carve)

    # Phase 3 selection: g2 is kept only if not clashing (MeshAlphaWrap.cs:992-996).
    if not drop_gc_check:
        premises.append(z3.Not(marked(c2)))
    if not drop_gn_check:
        premises.append(z3.Implies(n2 >= 0, z3.Not(marked(n2))))
    if not drop_reads_check:
        for z in cells:
            premises.append(z3.Implies(z3.And(k2 == INSERT, plan_reads2(z)), z3.Not(marked(z))))

    return premises, {
        'CARVE': CARVE, 'INSERT': INSERT, 'REQUEUE': REQUEUE,
        'k1': k1, 'k2': k2, 'c1': c1, 'n1': n1, 'c2': c2, 'n2': n2, 'x': x,
        'eval_reads2': eval_reads2, 'writes1': writes1, 'cav1': cav1,
        'writes2': writes2, 'cav2': cav2,
    }


def round_disjointness_obligations(timeout_ms):
    p, v = _round_model()
    p_no_gc, v_no_gc = _round_model(drop_gc_check=True)
    p_no_gn, v_no_gn = _round_model(drop_gn_check=True)
    p_no_cm, v_no_cm = _round_model(drop_carve_mark=True)
    p_no_rd, v_no_rd = _round_model(drop_reads_check=True)
    p_no_cl, v_no_cl = _round_model(drop_closure=True)

    return [
        check_expr('round_shared_outside_carvings_reachable', p,
                   z3.And(v['k1'] == v['CARVE'], v['k2'] == v['CARVE'], v['n1'] == v['n2'], v['n1'] >= 0),
                   'sat', timeout_ms, 'QF_UFLIA'),
        check_expr('round_insert_pair_reachable', p,
                   z3.And(v['k1'] == v['INSERT'], v['k2'] == v['INSERT'], v['writes1'](v['c1']), v['writes2'](v['c2'])),
                   'sat', timeout_ms, 'QF_UFLIA'),
        check_expr('parallel_apply_can_have_write_write_race', p,
                   z3.And(v['writes1'](v['x']), v['writes2'](v['x'])),
                   'unsat', timeout_ms, 'QF_UFLIA'),
        check_expr('earlier_kept_write_can_hit_later_kept_eval_read', p,
                   z3.And(v['writes1'](v['x']), v['eval_reads2'](v['x'])),
                   'unsat', timeout_ms, 'QF_UFLIA'),
        check_expr('later_insert_cavity_can_delete_earlier_carve_outside_neighbor', p,
                   z3.And(v['k1'] == v['CARVE'], v['k2'] == v['INSERT'], v['n1'] >= 0, v['cav2'](v['n1'])),
                   'unsat', timeout_ms, 'QF_UFLIA'),
        check_expr('mutant_drop_round_marked_gC_allows_insert_raw_conflict', p_no_gc,
                   z3.And(v_no_gc['k2'] == v_no_gc['INSERT'], v_no_gc['writes1'](v_no_gc['x']), v_no_gc['eval_reads2'](v_no_gc['x'])),
                   'sat', timeout_ms, 'QF_UFLIA'),
        check_expr('mutant_drop_round_marked_gN_allows_raw_conflict', p_no_gn,
                   z3.And(v_no_gn['writes1'](v_no_gn['x']), v_no_gn['eval_reads2'](v_no_gn['x'])),
                   'sat', timeout_ms, 'QF_UFLIA'),
        check_expr('mutant_drop_carve_mark_gC_allows_raw_conflict', p_no_cm,
                   z3.And(v_no_cm['writes1'](v_no_cm['x']), v_no_cm['eval_reads2'](v_no_cm['x'])),
                   'sat', timeout_ms, 'QF_UFLIA'),
        check_expr('mutant_drop_cavity_closure_allows_insert_to_delete_carve_outside', p_no_cl,
                   z3.And(v_no_cl['k1'] == v_no_cl['CARVE'], v_no_cl['k2'] == v_no_cl['INSERT'], v_no_cl['n1'] >= 0, v_no_cl['cav2'](v_no_cl['n1'])),
                   'sat', timeout_ms, 'QF_UFLIA'),
        check_expr('mutant_drop_insert_reads_check_allows_write_write_race', p_no_rd,
                   z3.And(v_no_rd['writes1'](v_no_rd['x']), v_no_rd['writes2'](v_no_rd['x'])),
                   'sat', timeout_ms, 'QF_UFLIA'),
    ]


def _source_constants():
    text = (ROOT / WRAP_SOURCE).read_text(encoding='utf-8-sig')
    return {name: float(re.search(r'const double ' + name + r' = ([0-9.e+-]+);', text).group(1))
            for name in ('MinNormal', 'FastFacetMin', 'FastFacetMax', 'FastW2Min')}


def replay_fp():
    """Witnesses at which the unscaled expression fails AND the guard of the pinned code (mirrored below) rejects the fast path."""
    c = _source_constants()
    f64, rnd = z3.Float64(), z3.RNE()
    fp = lambda x: z3.FPVal(x, f64)
    same = lambda expr, value: z3.is_true(z3.simplify(z3.fpEQ(expr, fp(value))))
    true = lambda expr: z3.is_true(z3.simplify(expr))

    def facet_fast_path(s_val, w2):
        # FacetCircumcenter: s >= FastFacetMin && s <= FastFacetMax, then w2 >= FastW2Min && !IsInfinity(w2)
        return z3.And(fp(s_val) >= fp(c['FastFacetMin']), fp(s_val) <= fp(c['FastFacetMax']),
                      z3.fpGEQ(w2, fp(c['FastW2Min'])), z3.Not(z3.fpIsInf(w2)))

    def hypot_fast_path(a, b):
        # SafeHypot: !IsInfinity(sum) && (a == 0 || a2 >= 4 MinNormal) && (b == 0 || b2 >= 4 MinNormal)
        a2, b2 = z3.fpMul(rnd, fp(a), fp(a)), z3.fpMul(rnd, fp(b), fp(b))
        return z3.And(z3.Not(z3.fpIsInf(z3.fpAdd(rnd, a2, b2))),
                      z3.Or(a == 0, z3.fpGEQ(a2, fp(4 * c['MinNormal']))),
                      z3.Or(b == 0, z3.fpGEQ(b2, fp(4 * c['MinNormal']))))

    # 1. Degree-5 numerator overflow at s = 2^210 (> FastFacetMax): u = (s, 0, 0), v = (0, s, 0): w2 = s^4 = inf.
    s_big = 2.0**210
    u2_big = z3.fpMul(rnd, fp(s_big), fp(s_big))
    vxw_big = z3.fpMul(rnd, fp(s_big), u2_big)
    num_big = z3.fpMul(rnd, u2_big, vxw_big)
    w2_big = z3.fpMul(rnd, u2_big, u2_big)

    # 2. Degree-5 numerator underflow at s = 2^-220 (< FastFacetMin).
    s_tiny = 2.0**-220
    u2_tiny = z3.fpMul(rnd, fp(s_tiny), fp(s_tiny))
    vxw_tiny = z3.fpMul(rnd, fp(s_tiny), u2_tiny)
    num_tiny = z3.fpMul(rnd, u2_tiny, vxw_tiny)
    w2_tiny = z3.fpMul(rnd, u2_tiny, u2_tiny)

    # 3. Mixed exponents: u = 2^-55, v = 2^-455 (s = 2^-55 is in range) -> w2 = 2^-1020 < FastW2Min, num = 2^-1075 -> 0.0.
    u_mix, v_mix = 2.0**-55, 2.0**-455
    w_mix = z3.fpMul(rnd, fp(u_mix), fp(v_mix))
    w2_mix = z3.fpMul(rnd, w_mix, w_mix)
    num_mix = z3.fpMul(rnd, z3.fpMul(rnd, fp(u_mix), fp(u_mix)), z3.fpMul(rnd, fp(v_mix), w_mix))

    # 4. Thin sliver: u = (1, 0, 0), v = (0, h, 0), h = 2^-540: w2 = h^2 = 0.0 -> 0/0 = NaN unscaled.
    h_sliv = 2.0**-540
    w2_sliv = z3.fpMul(rnd, fp(h_sliv), fp(h_sliv))
    nan_sliv = z3.fpDiv(rnd, fp(0.0), w2_sliv)

    # 5. SafeHypot(R, t) at R = t = 2^600: the squares overflow.
    r_big = 2.0**600
    r_big2 = z3.fpMul(rnd, fp(r_big), fp(r_big))

    # 6. SafeHypot(R, 0) at R = sqrt(1.499) * 2^-537: R^2 is subnormal-adjacent (below 4 MinNormal).
    r_sub = math.sqrt(1.499) * 2.0**-537
    r_sub2 = z3.fpMul(rnd, fp(r_sub), fp(r_sub))

    checks = {
        'degree5_numerator_overflows_at_2p210_outside_fast_range':
            same(num_big, math.inf) and s_big > c['FastFacetMax'] and not true(facet_fast_path(s_big, w2_big)),
        'degree5_numerator_underflows_at_2m220_outside_fast_range':
            same(num_tiny, 0.0) and s_tiny < c['FastFacetMin'] and not true(facet_fast_path(s_tiny, w2_tiny)),
        'mixed_exponent_numerator_flushes_below_fast_w2_min':
            same(w2_mix, 2.0**-1020) and same(num_mix, 0.0) and not true(facet_fast_path(u_mix, w2_mix)),
        'thin_sliver_w2_underflows_to_nan_and_fast_path_rejects':
            same(w2_sliv, 0.0) and true(z3.fpIsNaN(nan_sliv)) and not true(facet_fast_path(1.0, w2_sliv)),
        'hypot_squares_overflow_at_2p600_and_fast_path_rejects':
            same(r_big2, math.inf) and not true(hypot_fast_path(r_big, r_big)),
        'subnormal_hypot_square_below_4x_min_normal_rejects_fast_path':
            true(z3.fpGT(r_sub2, fp(0.0))) and true(z3.fpLT(r_sub2, fp(4.0 * c['MinNormal'])))
            and not true(hypot_fast_path(r_sub, 0.0)),
        'hypot_fast_path_accepts_an_ordinary_pair':
            true(hypot_fast_path(3.0, 4.0)) and true(facet_fast_path(1.0, z3.FPVal(1.0, f64))),
    }
    witnesses = {
        'degree5_overflow': {'s': s_big},
        'degree5_underflow': {'s': s_tiny},
        'mixed_exponent_flush': {'u': u_mix, 'v': v_mix, 'w2': 2.0**-1020},
        'sliver_w2_underflow': {'h': h_sliv, 'exact_yc': -2.0**537},
        'hypot_overflow': {'R': r_big},
        'hypot_subnormal': {'R': r_sub},
        'constants_read_from_source': c,
    }
    return checks, witnesses


# (mutation, target obligation) pairs: the obligation must be unsat in the model and sat in the model with the mutation.
EMPTY_BALL_CONTROLS = [('never_crosses', 'empty_ball_can_exceed_any_segment_point_radius'),
                       ('never_crosses', 'empty_ball_radius_is_attained_at_a_segment_point'),
                       ('far_endpoint', 'empty_ball_radius_is_attained_at_a_segment_point'),
                       ('far_endpoint', 'empty_ball_can_exceed_any_segment_point_radius')]
RESCALING_CONTROLS = [('lemmaA_term1', 'lemma_A_term1_x'),
                      ('lemmaA_term2', 'lemma_A_term2_x'),
                      ('lemmaA_denominator', 'lemma_A_denominator'),
                      ('shift1_without_preshift', 'lemma_B_branch_separate_shifts'),
                      ('shift1_without_preshift', 'lemma_B_branch_eu_ge_ev'),
                      ('shift2_without_preshift', 'lemma_B_branch_eu_lt_ev'),
                      ('branch2_wrong_direction', 'lemma_B_branch_eu_ge_ev'),
                      ('branch3_wrong_direction', 'lemma_B_branch_eu_lt_ev')]

ASSUMPTIONS = [
    'eval_reads2: the evaluation of a gate (evaluate, facet_empty_ball, dual_edge) reads only {g.C, g.N} U Plan.Reads, and '
    'PlanInsert\'s walk adds every cell it reads to Plan.Reads; these spans are not pinned or modelled.',
    'Pow2Exp, ScaleVec, SafeLength, SafePlaneSignedOffset are not modelled and not pinned: scaling by a power of two is exact '
    'unless the result is subnormal; the C# tests check the extreme-scale results.',
    'Pinned but unmodelled code (the round-loop spans, ApplyInsert, EmptyBallRadius outside its branches, the rest of '
    'FacetCircumcenter) is pinned for drift detection only: a change forces a review, nothing is proved about it.',
    'Lemmas A and B hold over the reals and without premises on the code (polynomial/rational identities); they justify the '
    'formula, the pinned spans tie the transcription to the code.',
]


def mutated_controls(builder, controls, timeout_ms):
    rows = []
    for mutation, target in controls:
        row = next(r for r in builder(timeout_ms, mutation, 'control_' + mutation + '_') if r['name'].endswith(target))
        row['expected'] = 'sat'
        rows.append(row)
    return rows


def run(timeout_ms=8000):
    source_contract(WRAP_SOURCE, WRAP_ANCHORS)
    source_contract(DELAUNAY_SOURCE, DELAUNAY_ANCHORS)
    rows = (empty_ball_obligations(timeout_ms) + rescaling_obligations(timeout_ms)
            + mutated_controls(empty_ball_obligations, EMPTY_BALL_CONTROLS, timeout_ms)
            + mutated_controls(rescaling_obligations, RESCALING_CONTROLS, timeout_ms)
            + round_disjointness_obligations(timeout_ms))
    replays, witnesses = replay_fp()
    result = report(rows, replays=replays, witnesses=witnesses, assumptions=ASSUMPTIONS)
    result['passed'] &= all(replays.values())
    return result


if __name__ == '__main__':
    raise SystemExit(main(run))
