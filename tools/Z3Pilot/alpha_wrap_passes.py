"""Local Z3 obligations and binary64 replays for AlphaWrapFeaturePass and AlphaWrapQualityPass.

What is shown (rows named lemma_* are real-arithmetic facts that hold for any code of that shape; they are not tied to constants or
rounding of the C#, and their *_control rows are one-term changes of the formula that go sat):
1. Miter shift (AlphaWrapFeaturePass.build_miters): the uncapped shift lies on both offset planes, and capping in dimensionless offset
   units gives |s_c| = M * offset (lemmas; that the binary64 product k * dl is M is not shown).
2. Crease point (crease_point): the point satisfies both plane equations (lemma).
3. Protected-edge grid: monotone two-sided clamping preserves interval overlap (lemma). SegmentGrid.ClampCell is tied to the code: its
   CellLimit and clamp returns are read from the C# source and no clamped index + 1 reaches Int32.MaxValue; the rerun on a source
   with CellLimit = 2^31 is sat.
4. unit_normal degeneracy threshold is invariant under a positive scale (lemma).
5. Concrete binary64 replays: Python mirrors of the OLD formulas at 2^600, 2^-600, 2^-540, 2^-537 and the SegmentGrid Int32 wrap show
   why each hardening is needed; they do not execute the C#.

What is pinned only for drift detection and not modelled: build_miters, crease_point, unit_normal, build_protected, angle and
SegmentGrid up to SegmentWithin (the spans of the anchors). SegmentTriangleWithin, SegmentWithin, SafePointSegmentDistance and AnyWithin
are not pinned: the C# tests (e.g. SegmentTriangleWithin_NearButDisjoint_DecidedByTheLinearDistance) are their check.
"""
import math
import sys
import z3

import re
from check_pilot_obligations import ROOT, check_expr, main, report, source_contract

FEATURE_SOURCE = 'mesh_ops/AlphaWrapFeaturePass.cs'
QUALITY_SOURCE = 'mesh_ops/AlphaWrapQualityPass.cs'

FEATURE_ANCHORS = [
    ('void build_miters()', 'static bool traverses(', 'd3a908ad1137abc61cc164b37fb00d96d55fe0340c936217e2717d0ed4059cd6'),
    ('static bool crease_point(Label a, Label b, Vector3d p, out Vector3d x)', 'bool crossing(', '2ed7c48e23b0519a600cdbad60c08cea5c52402f608f7367693d5b8f611b7929'),
    ('static bool unit_normal(Triangle3d t, out Vector3d n)', 'static void tri_edges(', '64c7f7d2acccf4040c5499c7a596e7535c98d305b5409a7f499fcc30cd58ca77'),
    ('sealed class SegmentGrid', 'static bool SegmentWithin(', 'f7a9ecb7f6c64eb9c0da9baee6c228898a0441819acb374950b91bd651324853'),
]

QUALITY_ANCHORS = [
    ('void build_protected()', 'static bool SegmentTriangleWithin(', 'dbc1d8465a367c5ad6bd19e7e5e499259b35682b419299077b53aec5b85193bc'),
    ('static double angle(Vector3d u, Vector3d v)', 'double normal_deviation(', 'ff2730e74594c050bb64b9a2c2a78c8d56fbbf6d4efa2e197d0d8f73240c3982'),
]

INT32_MAX = (1 << 31) - 1


def miter_and_crease_obligations():
    rows = []

    # 1. Miter direction norm and plane incidence in the orthonormal span of {n1, n2}:
    #    n1 = (1, 0), n2 = (c, s) with c^2 + s^2 = 1 and 1 + c > 0.
    c, s, dy, offset, M = z3.Reals('c s dy offset M')
    unit_prem = [c * c + s * s == 1, 1 + c > 0]
    dir_prem = unit_prem + [(1 + c) * dy == s, offset > 0, M > 0]

    rows.append(('miter_assumptions_sat', dir_prem, M == 4, 'sat', 'QF_NRA'))
    # dir = (1, dy), shift = (offset, dy * offset); n1 . shift = offset, n2 . shift = (c + s * dy) * offset
    rows.append((
        'lemma_miter_uncapped_on_both_planes',
        dir_prem,
        (c + s * dy) * offset != offset,
        'unsat',
        'QF_NRA',
    ))
    # control: the shift with a doubled second component (a one-term change of the shift) leaves the planes
    rows.append((
        'lemma_miter_uncapped_on_both_planes_control',
        dir_prem,
        (c + s * (2 * dy)) * offset != offset,
        'sat',
        'QF_NRA',
    ))

    # Dimensionless cap: |dir|^2 = dl^2, k = M / dl, the capped shift s_c = (k * offset) * dir has |s_c| = M * offset.
    # A lemma in real arithmetic: k * dl == M is the premise; that the binary64 product k * dl is M is NOT shown here.
    dl, k = z3.Reals('dl k')
    cap_prem = [dl > 0, M > 0, offset > 0, dl > M, k * dl == M]
    rows.append(('miter_cap_assumptions_sat', cap_prem, M == 4, 'sat', 'QF_NRA'))
    rows.append((
        'lemma_miter_capped_norm',
        cap_prem,
        (k * offset) * (k * offset) * (dl * dl) > (M * offset) * (M * offset),
        'unsat',
        'QF_NRA',
    ))
    # control, the same obligation with the cap removed (k = 1): the shift exceeds M * offset, the cap is what holds the bound
    rows.append((
        'lemma_miter_capped_norm_control',
        [dl > 0, M > 0, offset > 0, dl > M, k == 1],
        (k * offset) * (k * offset) * (dl * dl) > (M * offset) * (M * offset),
        'sat',
        'QF_NRA',
    ))

    # 2. Crease point incidence and nearest-point orthogonality
    r1, r2, c1, c2 = z3.Reals('r1 r2 c1 c2')
    det = 1 - c * c
    crease_prem = [
        det > 0,
        det * c1 == r1 - c * r2,
        det * c2 == r2 - c * r1,
    ]
    rows.append(('crease_assumptions_sat', crease_prem, c != 0, 'sat', 'QF_NRA'))
    # n1 . (x - p) = c1 + c * c2 == r1, n2 . (x - p) = c * c1 + c2 == r2
    rows.append((
        'lemma_crease_point_on_both_planes',
        crease_prem,
        z3.Or(c1 + c * c2 != r1, c * c1 + c2 != r2),
        'unsat',
        'QF_NRA',
    ))
    # Negative control: dropping -c * r2 breaks plane incidence when c != 0 and r2 != 0
    rows.append((
        'lemma_crease_point_on_both_planes_control',
        [det > 0, det * c1 == r1, det * c2 == r2, c != 0, r2 != 0],
        c1 + c * c2 != r1,
        'sat',
        'QF_NRA',
    ))
    return rows


def grid_clamping_obligations():
    rows = []

    def clamp_prot(v):
        return z3.If(v < -1, -1, z3.If(v > 66, 66, v))

    a0, a1, b0, b1 = z3.Ints('a0 a1 b0 b1')
    overlap = [a0 <= a1, b0 <= b1, a0 <= b1, b0 <= a1]
    rows.append(('protected_clamp_assumptions_sat', overlap, a0 < -1, 'sat', 'QF_LIA'))
    rows.append((
        'lemma_protected_clamp_preserves_overlap',
        overlap,
        z3.Or(clamp_prot(a1) < clamp_prot(b0), clamp_prot(b1) < clamp_prot(a0)),
        'unsat',
        'QF_LIA',
    ))
    # Negative control: clamping only a while leaving b unclamped drops overlaps outside [-1, 66]
    rows.append((
        'lemma_protected_clamp_preserves_overlap_control',
        overlap,
        z3.Or(clamp_prot(a1) < b0, b1 < clamp_prot(a0)),
        'sat',
        'QF_LIA',
    ))

    # SegmentGrid: ClampCell (read from the C# source) keeps a clamped cell index within +-CellLimit, so ++x never wraps int.MaxValue.
    # CellLimit and the two clamp returns are taken from the source text; the mutated rerun reads a one-change copy of the source.
    def clamp_model(text):
        limit = 1 << int(re.search(r'const int CellLimit = 1 << (\d+);', text).group(1))
        body = text[text.index('static int ClampCell(double f)'):]
        body = body[:body.index('}') + 1] if body.index('}') > 0 else body
        assert 'if (f <= -CellLimit) return -CellLimit;' in body and 'if (f >= CellLimit) return CellLimit;' in body, 'ClampCell form changed'
        return limit
    src_text = (ROOT / FEATURE_SOURCE).read_text(encoding='utf-8-sig')
    x = z3.Int('x')

    def clamp_row(name, limit, expected):
        y = z3.If(x <= -limit, -limit, z3.If(x >= limit, limit, x))
        return (name, [], z3.Or(y + 1 > INT32_MAX, y < -limit), expected, 'QF_LIA')

    rows.append(clamp_row('segment_grid_clamp_cell_never_wraps_int32', clamp_model(src_text), 'unsat'))
    mutated = src_text.replace('const int CellLimit = 1 << 28;', 'const int CellLimit = 1 << 31;', 1)
    assert mutated != src_text
    rows.append(clamp_row('segment_grid_clamp_cell_never_wraps_int32_control', clamp_model(mutated), 'sat'))
    return rows


def scale_invariance_obligations():
    rows = []
    # unit_normal degeneracy test |u x v| > 1e-12 * L is invariant under positive scale s > 0
    s, area2_p, L_p = z3.Reals('s area2_p L_p')
    thr = z3.Q(1, 10**12)
    area2 = s * s * area2_p
    L = s * s * L_p
    un_prem = [s > 0]
    rows.append(('lemma_unit_normal_scale_assumptions_sat', un_prem, area2_p > thr * L_p, 'sat', 'QF_NRA'))
    rows.append((
        'lemma_unit_normal_threshold_scale_invariance',
        un_prem,
        z3.Xor(area2_p > thr * L_p, area2 > thr * L),
        'unsat',
        'QF_NRA',
    ))
    # Negative control: forgetting to scale L with s^2 breaks threshold invariance
    rows.append((
        'lemma_unit_normal_threshold_scale_invariance_control',
        [s > 0, area2_p > 0, L_p > 0],
        z3.Xor(area2_p > thr * L_p, area2 > thr * L_p),
        'sat',
        'QF_NRA',
    ))
    return rows


def replay_fp():
    replays = []

    # 1. Miter shift at 2^600: old code computes s.Length = +Inf -> s * (M * offset / +Inf) = 0
    offset_big = math.ldexp(1.0, 600)
    eps = 1e-4
    inv_n = 1.0 / math.hypot(eps, 1.0)
    n1 = (eps * inv_n, inv_n, 0.0)
    n2 = (eps * inv_n, -inv_n, 0.0)
    c = n1[0] * n2[0] + n1[1] * n2[1]
    denom = max(1.0 + c, 1e-12)
    M = 4.0
    old_s_big = tuple((n1[k] + n2[k]) * (offset_big / denom) for k in range(3))
    old_sl_big = math.sqrt(sum(v * v for v in old_s_big))
    old_capped_big = tuple(v * (M * offset_big / old_sl_big) for v in old_s_big)
    dir_v = tuple((n1[k] + n2[k]) / denom for k in range(3))
    dl = math.sqrt(sum(v * v for v in dir_v))
    dir_cap = tuple(v * (M / dl) for v in dir_v) if dl > M else dir_v
    new_s_big = tuple(v * offset_big for v in dir_cap)
    ok_miter_big = (
        math.isinf(old_sl_big)
        and old_capped_big[0] == 0.0
        and abs(new_s_big[0] - M * offset_big) <= 1e-12 * M * offset_big
    )
    replays.append(dict(
        name='miter_shift_overflow_wipeout_2p600',
        old_sl=str(old_sl_big),
        old_sx=old_capped_big[0],
        new_sx_over_offset=new_s_big[0] / offset_big,
        passed=ok_miter_big,
    ))

    # 2. Miter shift at 2^-600: old code underflows s.Length to 0 and skips cap
    offset_small = math.ldexp(1.0, -600)
    old_s_small = tuple((n1[k] + n2[k]) * (offset_small / denom) for k in range(3))
    old_sl_small = math.sqrt(sum(v * v for v in old_s_small))
    old_out_small = old_s_small if not (old_sl_small > M * offset_small) else tuple(v * (M * offset_small / old_sl_small) for v in old_s_small)
    new_s_small = tuple(v * offset_small for v in dir_cap)
    ok_miter_small = (
        old_sl_small == 0.0
        and old_out_small[0] > 1000.0 * M * offset_small
        and abs(new_s_small[0] - M * offset_small) <= 1e-12 * M * offset_small
    )
    replays.append(dict(
        name='miter_shift_underflow_uncapped_2m600',
        old_sl=old_sl_small,
        old_ratio=old_out_small[0] / offset_small,
        new_ratio=new_s_small[0] / offset_small,
        passed=ok_miter_small,
    ))

    # 3. SegmentGrid r^2 underflow at 2^-537 and overflow at 2^600
    r_tiny = math.ldexp(1.0, -540)
    r_huge = math.ldexp(1.0, 600)
    d_far_huge = 2.0 * r_huge
    r_sub = math.ldexp(1.0, -537)
    d_sub_far = 1.1 * r_sub  # both d^2 and r^2 round to 2^-1074 -> false hit
    old_sub_false_hit = (d_sub_far * d_sub_far <= r_sub * r_sub)
    old_huge_false_hit = (d_far_huge * d_far_huge <= r_huge * r_huge)
    ok_sg_r2 = old_sub_false_hit and old_huge_false_hit and not (d_sub_far <= r_sub) and not (d_far_huge <= r_huge)
    replays.append(dict(
        name='segment_grid_r2_subnormal_and_overflow',
        old_sub_false_hit=old_sub_false_hit,
        old_huge_false_hit=old_huge_false_hit,
        passed=ok_sg_r2,
    ))

    # 4. SegmentGrid Int32 wrap on wide segment
    wide_len = 1e12
    h = 1.0
    steps_d = math.ceil(wide_len / (0.5 * h))
    ok_wide = (steps_d > INT32_MAX) and not (steps_d <= 4096)
    replays.append(dict(
        name='segment_grid_wide_segment_exceeds_int32',
        steps=steps_d,
        int32_max=INT32_MAX,
        passed=ok_wide,
    ))

    # 5. angle overflow at 2^600 and underflow at 2^-600
    lu_big = math.sqrt(r_huge * r_huge)
    u_small = math.ldexp(1.0, -600)
    lu_small = math.sqrt(u_small * u_small)
    ok_angle = math.isinf(lu_big) and (lu_small == 0.0)
    replays.append(dict(
        name='angle_overflow_and_underflow',
        lu_2p600=str(lu_big),
        lu_2m600=lu_small,
        passed=ok_angle,
    ))

    # 6. unit_normal overflow at 2^600 and underflow at 2^-600
    u_big = r_huge
    cross_big = u_big * u_big
    l_big = u_big * u_big
    old_un_big = cross_big > 1e-12 * l_big  # +Inf > +Inf is False
    old_un_small = (u_small * u_small) > 1e-12 * (u_small * u_small)  # 0 > 0 is False
    ok_un = (not old_un_big) and (not old_un_small)
    replays.append(dict(
        name='unit_normal_overflow_and_underflow',
        old_un_2p600=old_un_big,
        old_un_2m600=old_un_small,
        passed=ok_un,
    ))

    # 7. is_protected r^2 overflow at 2^600 and underflow to 0 at 2^-540
    d_prot_big = 10.0 * r_huge
    d_prot_tiny = 2.0 * r_tiny
    old_prot_far_big = (d_prot_big * d_prot_big <= r_huge * r_huge)  # +Inf <= +Inf -> True (false lock!)
    old_prot_far_tiny = (d_prot_tiny * d_prot_tiny <= r_tiny * r_tiny)  # 0 <= 0 -> True (false lock!)
    ok_prot = old_prot_far_big and old_prot_far_tiny and not (d_prot_tiny <= r_tiny) and not (d_prot_big <= r_huge)
    replays.append(dict(
        name='is_protected_r2_overflow_and_underflow',
        old_prot_far_2p600=old_prot_far_big,
        old_prot_far_2m540=old_prot_far_tiny,
        passed=ok_prot,
    ))
    return replays


def run(timeout_ms=120000):
    source_contract(FEATURE_SOURCE, FEATURE_ANCHORS)
    source_contract(QUALITY_SOURCE, QUALITY_ANCHORS)
    obligations = (
        miter_and_crease_obligations()
        + grid_clamping_obligations()
        + scale_invariance_obligations()
    )
    rows = [
        check_expr(name, prem, goal, expected, timeout_ms, logic)
        for name, prem, goal, expected, logic in obligations
    ]
    replays = replay_fp()
    out = report(rows, replays=replays)
    out['passed'] = out['passed'] and all(r['passed'] for r in replays)
    return out


if __name__ == '__main__':
    sys.exit(main(run))
