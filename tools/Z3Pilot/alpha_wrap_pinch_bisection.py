"""Local Z3 obligations, lemmas and binary64 replays for Alpha Wrap RefineNonManifold / PullPinchPoints (#1045).

What is checked against the C# text (rows without the `lemma_` prefix; each is read from the source and has a `_control_` row that
reruns it on a one-change copy of the source and must be sat):
  - pulled_pinch_point's accept test (`dx >= offset && dx <= PullMaxOffsets * offset`): an accepted pulled point is at most
    2 offsets from the input (the cap), and the test rejects the ray where cc lies inside the offset (it is the lower guard that does);
  - the Steiner limit guard `steiner >= MaxSteinerPoints` before the insertions of refine_non_manifold and of the refine_and_carve
    loop (steiner stays <= MaxSteinerPoints) and the `inserted == 0` break (a continuing round adds Steiner points);
  - sphere_entry's `disc < 0` rejection (no hit); a `disc <= 0` copy is sat (a tangent is a hit).
Lemmas (`lemma_*`, premise-level geometry, no C# text behind them): the pulled point's parameter, separation and clearance from the
offset ball, the law-of-sines angle bound, and the 1-Lipschitz bisection analysis (the C# does not prune; its exit bisection runs
60 fixed steps, so that section is design analysis of the alternative, not a model of the code).
Pinned for drift detection only, not modelled: project_to_offset and pinch_point. Not pinned: FirstEntry, rule_intersection,
cells_moved_by_manifold_step (LocalPinchTrials confirmation) and the option fields; nothing here proves them.
Real-arithmetic assumption: see ASSUMPTIONS in the report (binary64 is only replayed in Python mirrors).
Replays: pulled_pinch_point on inscribed tetrahedra (Soup 42 accepted at 1.5 offsets, Soup 28 rejected by the cap), the grazing
tangent (1-Lipschitz bisection 627 queries vs one discriminant test), rule_intersection's 60-step bisection stalls.
"""
from fractions import Fraction
import math
import re
import sys
import z3

from check_pilot_obligations import ROOT, check_expr, main, report, source_contract

WRAP_SOURCE = 'mesh_ops/MeshAlphaWrap.cs'
ORACLE_SOURCE = 'mesh_ops/AlphaWrapOracle.cs'

# Modelled: PullMaxOffsets and the accept test of pulled_pinch_point, the insertion guard of refine_and_carve_loop, the limit guard and
# the `inserted == 0` break of refine_non_manifold (obligations read from these spans; mutated source copies make them sat).
# Pinned for drift detection only, NOT modelled: project_to_offset (the ray premises of the lemmas) and pinch_point. Not pinned
# (nothing models them): FirstEntry, rule_intersection, cells_moved_by_manifold_step, the RefineNonManifold / PullPinchPoints options.
WRAP_ANCHORS = [
    ('internal const double PullMaxOffsets', '/// <summary>',
     '7fdcd5720faa08d121e1a8638ea1e075393fdd6799a5cba9e956e8f97924a711'),
    ('bool project_to_offset(int c, int i, Vector3d cc, out Vector3d p)', '// ---- post-processing ----',
     '419a5e5bdec44106c4e8c25db64cbdf941adb6d8b9f109e2320bc2005e0fb9b4'),
    ('if (insert) {', 'if (which == 1) rule1++;',
     '60bbc07c7bda0f50869c81990758e0698e0d94532c4f8904b417a4cea88d0a0e'),
    ('WrapStatus refine_non_manifold(bool confirm = true)', '// (totals: the pinch refinement runs again after the quality refinement)',
     '07baa4065b2552b23f453327ed4e30d0d972600bf8865695513a1d9fa847b734'),
    ('bool pinch_point(int c, out Vector3d p)', 'bool pulled_pinch_point(int c, Vector3d cc, double depth, out Vector3d p)',
     '445cba7c7cd51c802296922b53ec35c86f6014d55543037d8b6e5a20ff73ed2d'),
    ('bool pulled_pinch_point(int c, Vector3d cc, double depth, out Vector3d p)', 'int[] pocketStamp = new int[0];',
     '96227d30a947e1678f3974c6ca53536f94eb88e65ac38a954006a44411540596'),
]

# sphere_entry: the discriminant test is modelled (read from the text). FirstEntry is not pinned.
ORACLE_ANCHORS = [
    ('static double sphere_entry(Vector3d a, Vector3d d, Vector3d c, double r, double tmax)', 'static double capsule_entry(',
     '241e2501cb1ecdeeb7c749caf78b81498acc21116318d6ee2bd1a51e21e81d8a'),
]


def _read(path):
    return (ROOT / path).read_text(encoding='utf-8-sig')


def _section(text, start, end):
    left = text.index(start)
    return text[left:text.index(end, left + len(start))]


def _parse_band(wrap):
    """The accept test of pulled_pinch_point read from the C# text: (lower guard, upper guard, PullMaxOffsets)."""
    sec = _section(wrap, 'bool pulled_pinch_point(int c, Vector3d cc, double depth, out Vector3d p)', 'int[] pocketStamp = new int[0];')
    m = re.search(r'if \(!\(([^\n]*)\)\)\s*return false;\s*p = x;', sec)
    if not m:
        raise ValueError('pulled_pinch_point: band guard not recognised')
    parts = [t.strip() for t in m.group(1).split('&&')]
    known = {'dx >= offset': 'lower', 'dx <= PullMaxOffsets * offset': 'upper'}
    if not parts or any(t not in known for t in parts):
        raise ValueError(f'pulled_pinch_point: band guard not recognised: {parts}')
    cap = re.search(r'internal const double PullMaxOffsets = ([0-9.]+);', wrap)
    if not cap:
        raise ValueError('PullMaxOffsets not recognised')
    return ('dx >= offset' in parts, 'dx <= PullMaxOffsets * offset' in parts, float(cap.group(1)))


def _parse_limit_guard(text):
    """True when `if (steiner >= MaxSteinerPoints) {` precedes the insertion in text (a `>` or other form returns False)."""
    return 'if (steiner >= MaxSteinerPoints) {' in text


def _insert_site_text(wrap):
    return _section(wrap, 'if (insert) {', 'if (which == 1) rule1++;')


def _pinch_round_text(wrap):
    return _section(wrap, 'int inserted = 0;', 'rounds++;')


# Spec of the band, ALPHA_WRAP_MANIFOLD_QUALITY.md (PullPinchPoints): a pulled point is at most 2 offsets from the input.
SPEC_BAND_OFFSETS = 2


def pull_pinch_geometry_obligations(wrap=None):
    """Lemmas about the pulled point (premise-level geometry, no C# text behind: lemma_*) and two obligations
    read from the C# accept test of pulled_pinch_point (the band guard and PullMaxOffsets)."""
    wrap = _read(WRAP_SOURCE) if wrap is None else wrap
    lower, upper, cap = _parse_band(wrap)
    rows = []

    def accept(dx, offset):
        conds = []
        if lower:
            conds.append(dx >= offset)
        if upper:
            conds.append(dx <= cap * offset)
        return z3.And(*conds) if conds else z3.BoolVal(True)

    # 1. Lemmas: parameter, containment and separation of x = c + t (q - c), t L = r - s (QF_NRA)
    r, s, L, t, d_cv, d_xv = z3.Reals('r s L t d_cv d_xv')
    d_cx = t * L   # |x - c| = t |q - c| for x on the segment c..q (definition of x, a lemma)
    sep_prem = [
        r > 0, s > 0, s < r,
        L > r - s,
        t * L == r - s,
        d_cv >= r,
        d_xv >= 0,
        d_cv <= d_cx + d_xv,  # triangle inequality |v - c| <= |x - c| + |x - v|
    ]
    rows.append(('lemma_pull_sep_assumptions_sat', sep_prem, z3.And(r == 12, s == 1, L == 12), 'sat', 'QF_NRA'))
    rows.append(('lemma_pulled_point_parameter_strictly_inside_segment', sep_prem, z3.Or(t <= 0, t >= 1), 'unsat', 'QF_NRA'))
    rows.append(('lemma_pulled_point_preserves_separation', sep_prem, d_xv < s, 'unsat', 'QF_NRA'))
    varc_prem = [
        r > 0, s > 0, s < r,
        L > r - s / 2,
        t * L == r - s / 2,
        d_cv >= r, d_xv >= 0,
        d_cv <= d_cx + d_xv,
    ]
    # control of the separation lemma: variant C (half depth, ALPHA_WRAP_MANIFOLD_QUALITY.md 2) is the lemma with depth s/2
    rows.append(('lemma_pulled_point_preserves_separation_control_variant_c_half_depth', varc_prem, d_xv < s, 'sat', 'QF_NRA'))

    # 2. Lemma: clearance from the open offset ball when cc is outside it (QF_LRA)
    alpha, delta, r2, s2, dc, dx, d_xy, d_yq = z3.Reals('alpha delta r2 s2 dc dx d_xy d_yq')
    sep_def = s2 == z3.If(delta <= alpha - delta, delta, alpha - delta)
    ray_outside = [
        alpha > delta, delta > 0, sep_def,
        r2 > s2, dc > delta, dc - delta > r2 - s2,
        dx == dc - (r2 - s2),
        d_yq >= 0, d_yq < delta, d_xy >= 0,
        dx <= d_xy + d_yq,
    ]
    rows.append(('lemma_pull_band_assumptions_sat', ray_outside, z3.And(alpha == 10, delta == 1, dx == z3.Q(3, 2)), 'sat', 'QF_LRA'))
    rows.append(('lemma_pulled_point_clears_open_offset_ball_when_cc_outside', ray_outside, d_xy <= 0, 'unsat', 'QF_LRA'))
    rows.append(('lemma_pulled_point_clears_open_offset_ball_control_ball_radius_2delta', [p for p in ray_outside[:-4]] + [d_yq >= 0, d_yq < 2 * delta, d_xy >= 0, dx <= d_xy + d_yq], d_xy <= 0, 'sat', 'QF_LRA'))

    # 3. From the C# text: the band guard accepts at most SPEC_BAND_OFFSETS offsets (PullMaxOffsets). QF_LRA.
    off, dxa = z3.Reals('off dx_accept')
    band_prem = [off > 0, dxa >= 0, accept(dxa, off)]
    rows.append(('pulled_point_accept_test_is_satisfiable', band_prem, dxa == 3 * off / 2, 'sat', 'QF_LRA'))
    rows.append(('pulled_point_accepted_only_within_the_spec_band_cap', band_prem, dxa > SPEC_BAND_OFFSETS * off, 'unsat', 'QF_LRA'))
    # 4. From the C# text: the accept test rejects the cc-inside-offset ray (dx <= |x - q_I| = dc + (r2 - s2) < delta, using
    #    oracle.Distance(x) <= dist(x, q_I)) whatever PullMaxOffsets is; only the lower guard `dx >= offset` rejects it.
    ray_inside = [
        alpha > delta, delta > 0, sep_def,
        r2 > s2, dc >= 0, dc < delta,
        delta - dc > r2 - s2,
        dx >= 0, dx <= dc + (r2 - s2),
    ]
    rows.append((
        'pulled_point_accept_test_rejects_the_cc_inside_offset_ray',
        ray_inside + [accept(dx, delta)], dx >= 0, 'unsat', 'QF_LRA'))
    rows.append((
        'pulled_point_accept_test_rejects_the_cc_inside_offset_ray_is_reachable_without_the_guard',
        ray_inside, dx < delta, 'sat', 'QF_LRA'))

    # 5. Lemma: angle bound e / (2R) >= s / (2 alpha) (law of sines; QF_NRA)
    a3, d3, s3, R3, e3 = z3.Reals('a3 d3 s3 R3 e3')
    ang_base = [a3 > d3, d3 > 0, s3 == z3.If(d3 <= a3 - d3, d3, a3 - d3), R3 > 0, e3 > 0]
    rows.append(('lemma_angle_bound_assumptions_sat', ang_base + [R3 <= a3, e3 >= s3], z3.And(a3 == 10, d3 == 1), 'sat', 'QF_NRA'))
    rows.append(('lemma_gate_facet_keeps_min_angle_bound', ang_base + [R3 <= a3, e3 >= s3], e3 * a3 < s3 * R3, 'unsat', 'QF_NRA'))
    rows.append(('lemma_gate_facet_keeps_min_angle_bound_control_manifold_flip_R_above_alpha', ang_base + [R3 > a3, e3 >= s3], e3 * a3 < s3 * R3, 'sat', 'QF_NRA'))
    rows.append(('lemma_gate_facet_keeps_min_angle_bound_control_half_separation', ang_base + [R3 <= a3, 2 * e3 >= s3], e3 * a3 < s3 * R3, 'sat', 'QF_NRA'))
    return rows


def band_mutation_rows():
    """Mutated reruns of the two obligations read from the C# text: each must be sat on a one-change copy of the source."""
    wrap = _read(WRAP_SOURCE)
    guard = 'if (!(dx >= offset && dx <= PullMaxOffsets * offset))'
    mutations = (
        ('pulled_point_accepted_only_within_the_spec_band_cap', 'cap_4_offsets',
         'internal const double PullMaxOffsets = 2.0;', 'internal const double PullMaxOffsets = 4.0;'),
        ('pulled_point_accepted_only_within_the_spec_band_cap', 'no_upper_guard', guard, 'if (!(dx >= offset))'),
        ('pulled_point_accept_test_rejects_the_cc_inside_offset_ray', 'no_lower_guard', guard, 'if (!(dx <= PullMaxOffsets * offset))'),
    )
    rows = []
    for target, name, old, new in mutations:
        if wrap.count(old) != 1:
            raise ValueError(f'band mutation {name}: expected one match')
        row = next(r for r in pull_pinch_geometry_obligations(wrap.replace(old, new)) if r[0] == target)
        rows.append((f'{target}_control_{name}',) + row[1:3] + ('sat', 'QF_LRA'))
    return rows


def _steiner_step_rows(prefix, wrap, guard_text):
    """One guarded insertion keeps steiner <= MaxSteinerPoints (the guard read from the C# text)."""
    st0, st1, max_st = z3.Ints('st0 st1 max_st')
    guard = _parse_limit_guard(guard_text)
    ok = z3.And(st0 < max_st) if guard else z3.BoolVal(True)   # guard `steiner >= Max` rejects st0 >= max_st
    prem = [max_st >= 1, 0 <= st0, st0 <= max_st, ok, st1 == st0 + 1]   # insert_steiner does steiner++ (MeshAlphaWrap.cs:1266)
    return [(f'{prefix}_insertion_keeps_the_point_limit', prem, st1 > max_st, 'unsat', 'QF_LIA'),
            (f'{prefix}_insertion_can_be_made_at_the_limit_minus_one', prem, st0 == max_st - 1, 'sat', 'QF_LIA')]


def refine_non_manifold_loop_obligations(wrap=None):
    """Steiner-count and round-progress obligations whose structure (limit guards, `inserted == 0` break) is read from the C# text."""
    wrap = _read(WRAP_SOURCE) if wrap is None else wrap
    rows = []
    # 1. The count: every insertion of the pinch round and of refine_and_carve (which runs after each round) sits behind
    #    `if (steiner >= MaxSteinerPoints)` and adds one to steiner (insert_steiner, :1266): steiner <= MaxSteinerPoints.
    rows += _steiner_step_rows('refine_non_manifold_pinch', wrap, _pinch_round_text(wrap))
    rows += _steiner_step_rows('refine_and_carve', wrap, _insert_site_text(wrap))
    # 2. Round progress: a round continues only when `inserted > 0`; each insertion adds one steiner point.
    pr = _pinch_round_text(wrap)
    has_zero_break = bool(re.search(r'if \(inserted == 0\)\s*break;', pr))
    st0, st1, ins, cont = z3.Ints('p_st0 p_st1 p_ins p_cont')
    prog = [0 <= st0, 0 <= ins, st1 == st0 + ins,   # inserted counts the successful insert_steiner calls (steiner++ each)
            cont == (z3.If(ins > 0, 1, 0) if has_zero_break else 1)]
    rows.append(('refine_non_manifold_continuing_round_adds_steiner_points', prog + [cont == 1], st1 <= st0, 'unsat', 'QF_LIA'))
    rows.append(('refine_non_manifold_round_can_continue', prog + [cont == 1], st1 == st0 + 1, 'sat', 'QF_LIA'))
    return rows


def loop_mutation_rows():
    wrap = _read(WRAP_SOURCE)
    rows = []
    pr = _pinch_round_text(wrap)
    old = 'if (steiner >= MaxSteinerPoints) {'
    bad = pr.replace(old, 'if (steiner > MaxSteinerPoints) {', 1)
    assert bad != pr
    mutated = wrap.replace(pr, bad, 1)
    rows.append(next(
        (f'refine_non_manifold_pinch_insertion_keeps_the_point_limit_control_guard_is_gt',) + r[1:3] + ('sat', 'QF_LIA')
        for r in _steiner_step_rows('refine_non_manifold_pinch', mutated, _pinch_round_text(mutated))
        if r[0].endswith('keeps_the_point_limit')))
    site = _insert_site_text(wrap)
    mutated = wrap.replace(site, site.replace(old, 'if (steiner > MaxSteinerPoints) {', 1), 1)
    rows.append(next(
        ('refine_and_carve_insertion_keeps_the_point_limit_control_guard_is_gt',) + r[1:3] + ('sat', 'QF_LIA')
        for r in _steiner_step_rows('refine_and_carve', mutated, _insert_site_text(mutated))
        if r[0].endswith('keeps_the_point_limit')))
    mutated = wrap.replace('if (inserted == 0)\n                    break;', '// removed')
    assert mutated != wrap
    rows.append(('refine_non_manifold_continuing_round_adds_steiner_points_control_no_zero_insert_break',)
                + next(r for r in refine_non_manifold_loop_obligations(mutated)
                       if r[0] == 'refine_non_manifold_continuing_round_adds_steiner_points')[1:3] + ('sat', 'QF_LIA'))
    return rows


def lipschitz_bisection_obligations(oracle=None):
    """Lemmas about a 1-Lipschitz bisection (design analysis; the C# exit bisection runs 60 fixed steps with no pruning, so no C#
    text is modelled by lemma_*) and the discriminant test of sphere_entry read from the C# text."""
    oracle = _read(ORACLE_SOURCE) if oracle is None else oracle
    rows = []

    s0, s1, s, delta, d_mid, d_s = z3.Reals('s0 s1 s delta d_mid d_s')
    sm = (s0 + s1) / 2
    dist_to_mid = z3.If(s >= sm, s - sm, sm - s)
    lip_domain = [delta > 0, s0 < s1, s0 <= s, s <= s1, d_mid >= 0, d_s >= 0]
    lip1_prem = lip_domain + [d_mid - d_s <= dist_to_mid, d_mid - delta > (s1 - s0) / 2]
    rows.append(('lemma_lipschitz_prune_assumptions_sat', lip1_prem, z3.And(s0 == 0, s1 == 1, delta == 1, d_mid == 2), 'sat', 'QF_LRA'))
    rows.append(('lemma_lipschitz_1_interval_pruning_sound', lip1_prem, d_s <= delta, 'unsat', 'QF_LRA'))
    rows.append((
        'lemma_lipschitz_1_interval_pruning_sound_control_quarter_width_guard',
        lip_domain + [d_mid - d_s <= dist_to_mid, d_mid - delta > (s1 - s0) / 4], d_s <= delta, 'sat', 'QF_LRA'))
    rows.append((
        'lemma_lipschitz_1_interval_pruning_sound_control_2_lipschitz',
        lip_domain + [d_mid - d_s <= 2 * dist_to_mid, d_mid - delta > (s1 - s0) / 2], d_s <= delta, 'sat', 'QF_LRA'))

    u, del_g, eps, d_u, half_w = z3.Reals('u del_g eps d_u half_w')
    graz_prem = [del_g > 0, eps > 0, d_u >= 0, d_u * d_u == u * u + (del_g + eps) * (del_g + eps)]
    rows.append(('lemma_grazing_tangent_assumptions_sat', graz_prem, z3.And(u == 0, del_g == 1, eps == z3.Q(1, 1000)), 'sat', 'QF_NRA'))
    rows.append(('lemma_grazing_tangent_never_enters_offset', graz_prem, d_u <= del_g, 'unsat', 'QF_NRA'))
    band_prem = graz_prem + [half_w >= eps, u * u <= 2 * del_g * (half_w - eps)]
    rows.append((
        'lemma_grazing_band_assumptions_sat', band_prem,
        z3.And(del_g == 1, eps == z3.Q(1, 100), half_w == z3.Q(1, 10), u == z3.Q(1, 5)), 'sat', 'QF_NRA'))
    rows.append(('lemma_grazing_tangent_quadratic_band_defeats_lipschitz_pruning', band_prem, d_u - del_g > half_w, 'unsat', 'QF_NRA'))
    rows.append((
        'lemma_grazing_tangent_quadratic_band_defeats_lipschitz_pruning_control_outside_band',
        graz_prem + [half_w >= eps, u * u > (half_w - eps) * (2 * del_g + half_w + eps)], d_u - del_g > half_w, 'sat', 'QF_NRA'))

    # sphere_entry's rejection test read from the C#: `if (disc < 0) return -1;`
    m = re.search(r'double disc = B \* B - A \* C;\s*if \(disc (<=|<) 0\) return -1;', _section(
        oracle, 'static double sphere_entry(Vector3d a, Vector3d d, Vector3d c, double r, double tmax)', 'static double capsule_entry('))
    if not m:
        raise ValueError('sphere_entry: discriminant test not recognised')
    A, B, C, tau = z3.Reals('A B C tau')
    disc = B * B - A * C
    rejected = disc < 0 if m.group(1) == '<' else disc <= 0
    rows.append((
        'sphere_entry_rejected_discriminant_admits_no_hit',
        [A > 0, rejected], z3.And(tau >= 0, A * tau * tau + 2 * B * tau + C <= 0), 'unsat' if m.group(1) == '<' else 'sat', 'QF_NRA'))
    return rows


def sphere_entry_mutation_rows():
    oracle = _read(ORACLE_SOURCE)
    sec = _section(oracle, 'static double sphere_entry(Vector3d a, Vector3d d, Vector3d c, double r, double tmax)', 'static double capsule_entry(')
    if sec.count('if (disc < 0) return -1;') != 1:
        raise ValueError('sphere_entry mutation: expected one match')
    mutated = lipschitz_bisection_obligations(oracle.replace(sec, sec.replace('if (disc < 0) return -1;', 'if (disc <= 0) return -1;')))
    r0 = next(r for r in mutated if r[0] == 'sphere_entry_rejected_discriminant_admits_no_hit')
    return [('sphere_entry_rejected_discriminant_admits_no_hit_control_rejects_tangent',) + r0[1:3] + ('sat', 'QF_NRA')]


# ---- Python binary64 mirrors & exact rational predicates for replay_fp() ----

def _vsub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def _vadd(a, b):
    return (a[0] + b[0], a[1] + b[1], a[2] + b[2])


def _vmul(s, a):
    return (s * a[0], s * a[1], s * a[2])


def _vdot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def _vdist(a, b):
    d = _vsub(a, b)
    return math.sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2])


def _exact_orient3d(a, b, c, d):
    """Exact sign of ((b - a) x (c - a)) . (d - a) matching ExactPredicates.Orient3d."""
    ax, ay, az = Fraction(a[0]), Fraction(a[1]), Fraction(a[2])
    ux, uy, uz = Fraction(b[0]) - ax, Fraction(b[1]) - ay, Fraction(b[2]) - az
    vx, vy, vz = Fraction(c[0]) - ax, Fraction(c[1]) - ay, Fraction(c[2]) - az
    wx, wy, wz = Fraction(d[0]) - ax, Fraction(d[1]) - ay, Fraction(d[2]) - az
    det = wx * (uy * vz - uz * vy) + wy * (uz * vx - ux * vz) + wz * (ux * vy - uy * vx)
    return 1 if det > 0 else (-1 if det < 0 else 0)


def _exact_insphere(a, b, c, d, e):
    """Exact sign matching ExactPredicates.InSphere (+1 inside for Orient3d(a,b,c,d) > 0)."""
    ex, ey, ez = Fraction(e[0]), Fraction(e[1]), Fraction(e[2])
    aex, aey, aez = Fraction(a[0]) - ex, Fraction(a[1]) - ey, Fraction(a[2]) - ez
    bex, bey, bez = Fraction(b[0]) - ex, Fraction(b[1]) - ey, Fraction(b[2]) - ez
    cex, cey, cez = Fraction(c[0]) - ex, Fraction(c[1]) - ey, Fraction(c[2]) - ez
    dex, dey, dez = Fraction(d[0]) - ex, Fraction(d[1]) - ey, Fraction(d[2]) - ez
    ab = aex * bey - bex * aey
    bc = bex * cey - cex * bey
    cd = cex * dey - dex * cey
    da = dex * aey - aex * dey
    ac = aex * cey - cex * aey
    bd = bex * dey - dex * bey
    abc = aez * bc - bez * ac + cez * ab
    bcd = bez * cd - cez * bd + dez * bc
    cda = cez * da + dez * ac + aez * cd
    dab = dez * ab + aez * bd + bez * da
    alift = aex * aex + aey * aey + aez * aez
    blift = bex * bex + bey * bey + bez * bez
    clift = cex * cex + cey * cey + cez * cez
    dlift = dex * dex + dey * dey + dez * dez
    det = (dlift * abc - clift * dab) + (blift * cda - alift * bcd)
    return 1 if det < 0 else (-1 if det > 0 else 0)


def _mirror_pulled_pinch_point(cc, verts, q_in, offset, depth, pull_max_offsets=2.0):
    """1-to-1 binary64 mirror of MeshAlphaWrap.project_to_offset + pulled_pinch_point (MeshAlphaWrap.cs:1459, 1839)."""
    if not all(math.isfinite(c) for c in cc):
        return False, None, None
    r = min(_vdist(cc, v) for v in verts)
    if not (r > depth):
        return False, None, None
    d_cc = _vdist(cc, q_in)
    if not (d_cc > 0.0):
        return False, None, None
    # Match MeshAlphaWrap.project_to_offset (lines 1471, 1477): dir = (cc - q_in) / dist; q = q_in + offset * dir
    diff = _vsub(cc, q_in)
    direction = (diff[0] / d_cc, diff[1] / d_cc, diff[2] / d_cc)
    q = _vadd(q_in, _vmul(offset, direction))
    # Strict first candidate test (pinch_point:1796)
    strict_ok = (_vdist(cc, q) <= r - depth) and (_exact_insphere(*verts, q) > 0)
    length = _vdist(cc, q)
    if not (length > r - depth):
        return False, None, (strict_ok, None)
    x = _vadd(cc, _vmul((r - depth) / length, _vsub(q, cc)))
    if not (_exact_insphere(*verts, x) > 0):
        return False, None, (strict_ok, None)
    dx = _vdist(x, q_in)
    if not (dx >= offset and dx <= pull_max_offsets * offset):
        return False, x, (strict_ok, dx)
    return True, x, (strict_ok, dx)


def _mirror_sphere_entry(a, d, c, r, tmax):
    """1-to-1 binary64 mirror of AlphaWrapOracle.sphere_entry (AlphaWrapOracle.cs:566-577)."""
    m = _vsub(a, c)
    C = _vdot(m, m) - r * r
    if C <= 0.0:
        return 0.0
    A = _vdot(d, d)
    B = _vdot(m, d)
    if A == 0.0 or B >= 0.0:
        return -1.0
    disc = B * B - A * C
    if disc < 0.0:
        return -1.0
    t = (-B - math.sqrt(disc)) / A
    return t if (0.0 <= t <= tmax) else -1.0


def _lipschitz_bisect_point_count(a, b, c, delta, max_depth=55):
    """1-Lipschitz interval-pruning bisection (Portaneri et al. App. E) against point obstacle c."""
    d = _vsub(b, a)
    seg_len = math.sqrt(_vdot(d, d))
    stack = [(0.0, 1.0, 0)]
    evals = 0
    max_reached = 0
    while stack:
        t0, t1, depth = stack.pop()
        if depth > max_reached:
            max_reached = depth
        tm = 0.5 * (t0 + t1)
        pm = _vadd(a, _vmul(tm, d))
        dm = _vdist(pm, c)
        evals += 1
        if dm <= delta:
            return tm, evals, max_reached
        if dm - delta > 0.5 * (t1 - t0) * seg_len:
            continue  # 1-Lipschitz prune
        if depth < max_depth and tm > t0 and tm < t1:
            stack.append((tm, t1, depth + 1))
            stack.append((t0, tm, depth + 1))
    return -1.0, evals, max_reached


def _rule_intersection_exit_bisect(a, b, dist_fn, offset):
    """1-to-1 binary64 mirror of MeshAlphaWrap.rule_intersection exit bisection (MeshAlphaWrap.cs:1383-1388)."""
    d = _vsub(b, a)
    lo, hi = 0.0, 1.0
    mid_stalls = 0
    coord_stalls = 0
    seen_p = set()
    prev_p = None
    for _ in range(60):
        mid = 0.5 * (lo + hi)
        if mid == lo or mid == hi:
            mid_stalls += 1
        p_mid = _vadd(a, _vmul(mid, d))
        if p_mid == prev_p:
            coord_stalls += 1
        seen_p.add(p_mid)
        prev_p = p_mid
        if dist_fn(p_mid) > offset:
            hi = mid
        else:
            lo = mid
    p_end = _vadd(a, _vmul(hi, d))
    return p_end, mid_stalls, coord_stalls, 60 - len(seen_p)


def _inscribed_3d_tet(cc_z, r):
    """Non-degenerate positively-oriented 3D tetrahedron inscribed on B((0, 0, cc_z), r) with south pole v0."""
    # Pythagorean (0.8, 0.6, 1.0): every vertex lies on the sphere; v0 at south pole makes |x - v0| == depth tight.
    return [
        (0.0, 0.0, cc_z - r),
        (-0.8 * r, 0.0, cc_z + 0.6 * r),
        (0.8 * r, 0.0, cc_z + 0.6 * r),
        (0.0, 0.8 * r, cc_z + 0.6 * r),
    ]


def replay_fp():
    replays = []

    # 1. PullPinchPoints replay on non-degenerate 3D inscribed tetrahedra: Soup 42 (1.5*offset) & Soup 28 (3.3*offset)
    alpha, offset = 1.0, 0.1
    depth = min(offset, alpha - offset)
    q_in = (0.0, 0.0, 0.0)
    cc42, r42 = (0.0, 0.0, 1.26), 1.21
    verts42 = _inscribed_3d_tet(1.26, r42)
    orient42 = _exact_orient3d(*verts42)
    ok42, x42, (strict42, dx42) = _mirror_pulled_pinch_point(cc42, verts42, q_in, offset, depth)
    min_sep42 = min(_vdist(x42, v) for v in verts42) if x42 is not None else 0.0

    cc28, r28 = (0.0, 0.0, 1.50), 1.27
    verts28 = _inscribed_3d_tet(1.50, r28)
    orient28 = _exact_orient3d(*verts28)
    ok28, _x28, (strict28, dx28) = _mirror_pulled_pinch_point(cc28, verts28, q_in, offset, depth)
    replays.append(dict(
        name='pulled_pinch_point_soup42_and_soup28_replay',
        orient_positive=(orient42 > 0 and orient28 > 0),
        soup42_strict_failed=(not strict42),
        soup42_pulled_accepted=ok42,
        soup42_dx_over_offset=round(dx42 / offset, 6),
        soup42_sep_tight=(abs(min_sep42 - depth) <= 1e-12),
        soup28_strict_failed=(not strict28),
        soup28_capped_rejected=(not ok28),
        soup28_dx_over_offset=round(dx28 / offset, 6),
        passed=(orient42 > 0 and orient28 > 0
                and not strict42 and ok42 and abs(dx42 - 0.15) < 1e-12
                and abs(min_sep42 - depth) <= 1e-12
                and not strict28 and not ok28 and abs(dx28 - 0.33) < 1e-12),
    ))

    # 2. Grazing-tangent replay: eps = 2^-20 defeats 1-Lipschitz bisection (Omega(sqrt(delta/eps)) blow-up) vs O(1) sphere_entry
    delta = 0.01
    eps = math.ldexp(1.0, -20)
    a_g = (-0.5, delta + eps, 0.0)
    b_g = (0.5, delta + eps, 0.0)
    c_g = (0.0, 0.0, 0.0)
    t_analytic = _mirror_sphere_entry(a_g, _vsub(b_g, a_g), c_g, delta, 1.0)
    t_lip, lip_evals, lip_depth = _lipschitz_bisect_point_count(a_g, b_g, c_g, delta, max_depth=24)
    replays.append(dict(
        name='lipschitz_grazing_tangent_vs_analytic_sphere_entry_replay',
        analytic_result=t_analytic,
        lipschitz_result=t_lip,
        lipschitz_evals=lip_evals,
        lipschitz_depth=lip_depth,
        passed=(t_analytic == -1.0 and t_lip == -1.0 and lip_depth >= 19 and lip_evals >= 500),
    ))

    # 3. rule_intersection 60-step exit-bisection stall near t = 1 and at UTM 5e6
    off_near1 = 1.0 - math.ldexp(1.0, -50)
    _, stalls_t1, _, _ = _rule_intersection_exit_bisect(
        (0.0, 0.0, 0.0), (1.0, 0.0, 0.0), lambda p: p[0], off_near1
    )
    utm = 5.0e6
    p_utm, _, coord_stalls_utm, redundant_utm = _rule_intersection_exit_bisect(
        (utm, 0.0, 0.0), (utm + 1.0, 0.0, 0.0), lambda p: p[0] - utm, 1.0e-3
    )
    replays.append(dict(
        name='rule_intersection_exit_bisection_60step_stall_replay',
        near1_mid_stalls=stalls_t1,
        utm_coord_stalls=coord_stalls_utm,
        utm_redundant_evals=redundant_utm,
        utm_exit_err=abs((p_utm[0] - utm) - 1.0e-3),
        passed=(stalls_t1 >= 6 and coord_stalls_utm == 28 and redundant_utm == 30
                and abs((p_utm[0] - utm) - 1.0e-3) <= 1e-8),
    ))
    return replays


ASSUMPTIONS = [
    'Real arithmetic: the obligations are over the reals, the C# computes in binary64. There is no floating-point link; the '
    'binary64 replays are Python mirrors (not the C# code) of pulled_pinch_point, sphere_entry and the exit bisection.',
    'lemma_* rows are premise-level geometry or design analysis with no C# text behind them (the 1-Lipschitz bisection is not in '
    'the C#, which runs 60 fixed steps without pruning); they are labelled as lemmas.',
    'insert_steiner adds one to steiner per successful insertion (MeshAlphaWrap.cs:1266, not pinned); the parallel-round guard '
    '(steiner + keptInsertions) and the quality loop are not modelled.',
    'oracle.Distance(x) <= dist(x, q_I): the oracle distance is a minimum over the input, q_I is an input point (not pinned).',
]


def run(timeout_ms=120000):
    source_contract(WRAP_SOURCE, WRAP_ANCHORS)
    source_contract(ORACLE_SOURCE, ORACLE_ANCHORS)
    obligations = (
        pull_pinch_geometry_obligations()
        + band_mutation_rows()
        + refine_non_manifold_loop_obligations()
        + loop_mutation_rows()
        + lipschitz_bisection_obligations()
        + sphere_entry_mutation_rows()
    )
    rows = [
        check_expr(name, prem, goal, expected, timeout_ms, logic)
        for name, prem, goal, expected, logic in obligations
    ]
    replays = replay_fp()
    out = report(rows, replays=replays, assumptions=ASSUMPTIONS)
    out['passed'] = out['passed'] and all(r['passed'] for r in replays)
    return out


if __name__ == '__main__':
    sys.exit(main(run))
