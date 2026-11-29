"""Local Alpha Wrap oracle pruning obligations and binary64 boundary witnesses.

Modelled from mesh_ops/AlphaWrapOracle.cs: the face-plane bounding-box projection (face_separates: bmin / bmax are
bounds of N . p), the interval clip with sign-selected reciprocals (clip), and the control flow of gap_exceeds (which
comparison it uses; it is chosen from margin and l2 only, so the answer is monotone in gap) over a small binary format
(a binary64 multiplier is too slow to bit-blast, and the claim is about the branch structure, not the format). Every
unsat obligation has a mutated rerun that goes sat (the old or the wrong selection).
The slab slack derivation is in the C# comment at tet_rec (not modelled here); sphere_entry, Tet, Seg and box_box_apart
are not pinned (their behaviour is tested in AlphaWrapOraclePruningTests.cs). The binary64 witnesses at the end are arithmetic
facts about the inputs of the matching C# tests (they do not run the C#; the C# tests do).
"""
from fractions import Fraction
import math

import z3

from check_pilot_obligations import check_expr, main, report, source_contract

SOURCE = 'mesh_ops/AlphaWrapOracle.cs'
ANCHORS = [
    ('bool face_separates(', 'static bool gap_exceeds(',
     'b91dc03d6de8a1afe95786f97f68c00ccc89d58f342b038917503eff82c9f105'),
    ('static bool gap_exceeds(', 'static bool box_box_apart(',
     '64ca7610f335bcdbfaec68bd7e33e7ef6da6e8e19b40521584a8fabb944c7135'),
    ('static bool clip(', 'double primitive_entry_once(',
     '000cd55952b16b8fdd2c1d2fd50b675ffb8ec1c9cc94aff7aa726d1a9770f72e'),
]


def face_projection_obligations(timeout_ms):
    nx, ny, nz = z3.Reals('nx ny nz')
    mnx, mny, mnz = z3.Reals('mnx mny mnz')
    mxx, mxy, mxz = z3.Reals('mxx mxy mxz')
    px, py, pz = z3.Reals('px py pz')
    premises = [
        mnx <= px, px <= mxx,
        mny <= py, py <= mxy,
        mnz <= pz, pz <= mxz,
    ]
    lo = lambda a, b: z3.If(a <= b, a, b)
    hi = lambda a, b: z3.If(a >= b, a, b)
    dot = nx * px + ny * py + nz * pz

    def bmin(select_lo=True):
        f = lo if select_lo else hi
        return f(nx * mnx, nx * mxx) + f(ny * mny, ny * mxy) + f(nz * mnz, nz * mxz)

    def bmax(select_hi=True):
        f = hi if select_hi else lo
        return f(nx * mnx, nx * mxx) + f(ny * mny, ny * mxy) + f(nz * mnz, nz * mxz)

    naive_min = nx * mnx + ny * mny + nz * mnz
    return [
        check_expr('face_box_projection_reachable', premises,
                   z3.And(nx < 0, ny > 0, mnx < px, px < mxx), 'sat', timeout_ms, 'QF_NRA'),
        check_expr('face_box_projection_can_overestimate_lower_bound', premises,
                   bmin() > dot, 'unsat', timeout_ms, 'QF_NRA'),
        check_expr('face_box_projection_can_underestimate_upper_bound', premises,
                   bmax() < dot, 'unsat', timeout_ms, 'QF_NRA'),
        # mutated reruns: the sign selection of the C# (Math.Min / Math.Max of N_k mn_k, N_k mx_k) swapped, or removed
        check_expr('mutated_bmin_selects_max_can_overestimate_lower_bound', premises,
                   bmin(False) > dot, 'sat', timeout_ms, 'QF_NRA'),
        check_expr('mutated_bmax_selects_min_can_underestimate_upper_bound', premises,
                   bmax(False) < dot, 'sat', timeout_ms, 'QF_NRA'),
        check_expr('mutated_bmin_without_sign_selection_can_overestimate_lower_bound', premises,
                   naive_min > dot, 'sat', timeout_ms, 'QF_NRA'),
    ]


def clip_interval_obligations(timeout_ms):
    # For lo <= x <= hi and inv_lo <= inv <= inv_hi with inv_lo, inv_hi of the same sign,
    # the sign-selected products of clip() enclose x * inv for both positive and negative directions.
    lo, x, hi, inv_lo, inv, inv_hi = z3.Reals('clip_lo clip_x clip_hi inv_lo inv inv_hi')
    pos_premises = [lo <= x, x <= hi, 0 <= inv_lo, inv_lo <= inv, inv <= inv_hi]
    neg_premises = [lo <= x, x <= hi, inv_lo <= inv, inv <= inv_hi, inv_hi <= 0]

    def pos(selected=True):
        a, b = (inv_lo, inv_hi) if selected else (inv_hi, inv_lo)
        return (lo * z3.If(lo >= 0, a, b), hi * z3.If(hi >= 0, b, a))

    def neg(selected=True):
        a, b = (inv_lo, inv_hi) if selected else (inv_hi, inv_lo)
        return (hi * z3.If(hi >= 0, a, b), lo * z3.If(lo >= 0, b, a))

    def misses(bounds):
        ta, tb = bounds
        return z3.Or(ta > x * inv, tb < x * inv)

    return [
        check_expr('clip_interval_pos_reachable', pos_premises,
                   z3.And(lo < 0, hi > 0, inv_lo < inv_hi), 'sat', timeout_ms, 'QF_NRA'),
        check_expr('clip_interval_pos_can_miss_exact_product', pos_premises,
                   misses(pos()), 'unsat', timeout_ms, 'QF_NRA'),
        check_expr('mutated_clip_pos_unselected_reciprocal_can_miss_exact_product', pos_premises,
                   misses(pos(False)), 'sat', timeout_ms, 'QF_NRA'),
        check_expr('clip_interval_neg_reachable', neg_premises,
                   z3.And(lo < 0, hi > 0, inv_lo < inv_hi), 'sat', timeout_ms, 'QF_NRA'),
        check_expr('clip_interval_neg_can_miss_exact_product', neg_premises,
                   misses(neg()), 'unsat', timeout_ms, 'QF_NRA'),
        check_expr('mutated_clip_neg_unselected_reciprocal_can_miss_exact_product', neg_premises,
                   misses(neg(False)), 'sat', timeout_ms, 'QF_NRA'),
    ]


EB, SB = 5, 7          # the small binary format of the gap_exceeds model: min normal 2^-14, max about 2^16
DIV_SB = 5


def gap_exceeds_obligations(timeout_ms):
    """The control flow of gap_exceeds (and the Tet constructor's gap2) over a small format.

    new: the squared comparison is taken iff gap2 is normal and finite, whatever gap is, else the unsquared one;
    old: the squared comparison was taken iff gap * gap was also normal and finite, so the path depended on gap.
    Monotone in gap: gap1 <= gap2 and the answer at gap1 is true imply true at gap2.
    The monotone proof is for any gap2, len, lim and margin (they do not depend on gap: the path is fixed before gap enters),
    so it splits into the two comparisons; the mutated rerun and the reachability keep the related values
    (gap2 = margin^2 * l2, len = sqrt(l2), lim = margin * len) so that the old rule's counterexample is a real one of the model.
    """
    fs = z3.FPSort(EB, SB)
    rm = z3.RNE()
    zero = z3.FPVal(0.0, fs)
    min_normal = z3.FPVal(2.0 ** (2 - 2 ** (EB - 1)), fs)
    margin, l2, g1, g2 = (z3.FP(n, fs) for n in ('margin', 'l2', 'gap_a', 'gap_b'))
    m2 = z3.fpMul(rm, margin, margin)
    normal = lambda v: z3.And(z3.fpGEQ(v, min_normal), z3.Not(z3.fpIsInf(v)))
    gap2 = z3.fpMul(rm, m2, l2)                     # the Tet constructor's Gap2 when m2 is normal and finite (else NaN: path B)
    path_a_ok = z3.And(z3.fpGT(l2, zero), normal(m2), normal(gap2))
    length = z3.fpSqrt(rm, l2)
    lim = z3.fpMul(rm, margin, length)

    def result(gap, old):
        sq = z3.fpMul(rm, gap, gap)
        unsquared = z3.If(normal(lim), z3.fpGT(gap, lim), z3.fpGT(z3.fpDiv(rm, gap, length), margin))
        if old:
            return z3.If(z3.And(path_a_ok, normal(sq)), z3.fpGT(sq, gap2), unsquared)
        return z3.If(path_a_ok, z3.fpGT(sq, gap2), unsquared)

    base = [z3.fpGT(margin, zero), z3.fpGT(l2, zero), z3.Not(z3.fpIsInf(l2)), z3.Not(z3.fpIsNaN(margin)),
            z3.fpGT(g1, zero), z3.fpLEQ(g1, g2), z3.Not(z3.fpIsInf(g2)), z3.Not(z3.fpIsNaN(g2)), z3.Not(z3.fpIsNaN(l2)),
            z3.Not(z3.fpIsInf(margin))]
    # the new rule, branch by branch, for any (gap2, len, lim, margin) with the premises the C# establishes before gap enters
    fgap2, flen, flim, fmargin = (z3.FP(n, fs) for n in ('any_gap2', 'any_len', 'any_lim', 'any_margin'))
    free = [z3.fpGT(g1, zero), z3.fpLEQ(g1, g2), z3.Not(z3.fpIsInf(g2)), z3.Not(z3.fpIsNaN(g2)),
            z3.fpGT(flen, zero), z3.Not(z3.fpIsInf(flen)), z3.Not(z3.fpIsNaN(flen)), z3.fpGT(fmargin, zero), z3.Not(z3.fpIsNaN(fmargin)),
            z3.Not(z3.fpIsInf(fmargin)), z3.Not(z3.fpIsNaN(flim)), z3.Not(z3.fpIsNaN(fgap2))]
    sq1, sq2 = z3.fpMul(rm, g1, g1), z3.fpMul(rm, g2, g2)
    sq_nonmono = z3.And(z3.fpGT(sq1, fgap2), z3.Not(z3.fpGT(sq2, fgap2)))
    lim_nonmono = z3.And(z3.fpGT(g1, flim), z3.Not(z3.fpGT(g2, flim)))
    # the divided comparison alone (a division is the expensive part for the solver): the same claim in the format (5, DIV_SB)
    ds = z3.FPSort(EB, DIV_SB)
    dg1, dg2, dlen, dmargin = (z3.FP(n, ds) for n in ('div_gap_a', 'div_gap_b', 'div_len', 'div_margin'))
    dfree = [z3.fpGT(dg1, z3.FPVal(0.0, ds)), z3.fpLEQ(dg1, dg2), z3.Not(z3.fpIsInf(dg2)), z3.Not(z3.fpIsNaN(dg2)),
             z3.fpGT(dlen, z3.FPVal(0.0, ds)), z3.Not(z3.fpIsInf(dlen)), z3.Not(z3.fpIsNaN(dlen)), z3.Not(z3.fpIsNaN(dmargin))]
    div_nonmono = z3.And(z3.fpGT(z3.fpDiv(rm, dg1, dlen), dmargin), z3.Not(z3.fpGT(z3.fpDiv(rm, dg2, dlen), dmargin)))
    old_nonmonotone = z3.And(result(g1, True), z3.Not(result(g2, True)))
    return [
        check_expr('gap_exceeds_squared_path_reachable', base,
                   z3.And(path_a_ok, normal(z3.fpMul(rm, g1, g1))), 'sat', timeout_ms),
        check_expr('gap_exceeds_unsquared_path_reachable', base,
                   z3.And(z3.Not(path_a_ok), normal(lim)), 'sat', timeout_ms),
        check_expr('gap_exceeds_squared_comparison_is_monotone_in_gap', free, sq_nonmono, 'unsat', timeout_ms),
        check_expr('gap_exceeds_limit_comparison_is_monotone_in_gap', free, lim_nonmono, 'unsat', timeout_ms),
        check_expr('gap_exceeds_divided_comparison_is_monotone_in_gap', dfree, div_nonmono, 'unsat', timeout_ms),
        check_expr('mutated_gap_exceeds_path_chosen_by_gap_squared_is_not_monotone', base,
                   old_nonmonotone, 'sat', timeout_ms),
    ]


def replay_fp():
    f64, rnd = z3.Float64(), z3.RNE()
    fp = lambda x: z3.FPVal(x, f64)
    same = lambda expr, value: z3.is_true(z3.simplify(z3.fpEQ(expr, fp(value))))

    # 1. Tiny margin at 2^126 scale: margin^2 * l2 underflows to 0 while gap^2 stays positive.
    l2_large = 2.0**504
    len_large = 2.0**252
    tiny_margin = 2.0**-600
    gap_inside = 0.5 * tiny_margin * len_large
    m2_l2_under = z3.fpMul(rnd, z3.fpMul(rnd, fp(tiny_margin), fp(tiny_margin)), fp(l2_large))
    gap2_inside = z3.fpMul(rnd, fp(gap_inside), fp(gap_inside))
    unsquared_lim_under = z3.fpMul(rnd, fp(tiny_margin), fp(len_large))

    # 2. Subnormal margin^2 at 2^125 scale: margin^2 rounds down by 33% so (margin^2)*l2 falsely separates 0.85*margin.
    sub_margin = math.sqrt(1.499) * 2.0**-537
    l2_sub = 2.0**500
    len_sub = 2.0**250
    sub_gap = 0.85 * sub_margin * len_sub
    sub_m2 = z3.fpMul(rnd, fp(sub_margin), fp(sub_margin))
    sub_gap2 = z3.fpMul(rnd, sub_m2, fp(l2_sub))
    sub_g2 = z3.fpMul(rnd, fp(sub_gap), fp(sub_gap))

    # 3. 2D subnormal box_box_dist_sqr: dx = dy = 0.6 * sub_margin rounds up while margin^2 rounds down.
    d_xy = 0.6 * sub_margin
    d_xy2 = z3.fpMul(rnd, fp(d_xy), fp(d_xy))
    box_dist2 = z3.fpAdd(rnd, d_xy2, d_xy2)

    # 4. Huge margin at 2^-126 scale: margin^2 * l2 overflows to +inf while unsquared product is finite.
    l2_small = 2.0**-504
    len_small = 2.0**-252
    huge_margin = 2.0**600
    gap_outside = 2.0 * huge_margin * len_small
    m2_l2_over = z3.fpMul(rnd, z3.fpMul(rnd, fp(huge_margin), fp(huge_margin)), fp(l2_small))
    unsquared_lim_over = z3.fpMul(rnd, fp(huge_margin), fp(len_small))

    # 5. Subnormal segment direction: 1 / dir overflows to +inf, turning (mn - o) * inv into +inf.
    h = 2.0**-1026
    sub_dir = 2.0 * h
    inv_sub = z3.fpDiv(rnd, fp(1.0), fp(sub_dir))
    mul_overflow = z3.fpMul(rnd, fp(h), inv_sub)
    direct_div = z3.fpDiv(rnd, fp(h), fp(sub_dir))

    # 6. UTM small radius: mn - r rounds upward (inward), whereas nextafter downward encloses exact mn - r.
    y0 = 5712043.5
    ulp = 2.0**-30
    r_utm = 1.4 * ulp
    rounded_sub = z3.fpSub(rnd, fp(y0), fp(r_utm))
    widened_sub = math.nextafter(y0 - r_utm, -math.inf)

    # 7. Opposite 3-rounding error in clip exceeds 1 ulp; outward interval bracketing keeps [t0, t1] non-empty.
    px, py = 2.9800848651405232e-12, 3.265311463278164e-12
    r_clip = 6.881275750678796e-29
    ax, ay = -752.9165473261443, -833.5095509181443
    bx, by = 902.686155529702, 999.3106603747793
    dx_c, dy_c = bx - ax, by - ay
    ix_c, iy_c = 1.0 / dx_c, 1.0 / dy_c
    old_tb_x = math.nextafter((math.nextafter(px + r_clip, math.inf) - ax) * ix_c, math.inf)
    old_ta_y = math.nextafter((math.nextafter(py - r_clip, -math.inf) - ay) * iy_c, -math.inf)
    new_tb_x = math.nextafter(math.nextafter(math.nextafter(px + r_clip, math.inf) - ax, math.inf) * math.nextafter(ix_c, math.inf), math.inf)
    new_ta_y = math.nextafter(math.nextafter(math.nextafter(py - r_clip, -math.inf) - ay, -math.inf) * math.nextafter(iy_c, -math.inf), -math.inf)

    checks = {
        'tiny_margin_squared_underflows_while_unsquared_prevents_false_separation':
            same(m2_l2_under, 0.0) and same(gap2_inside, 2.0**-698)
            and same(unsquared_lim_under, 2.0**-348) and gap_inside <= tiny_margin * len_large,
        'subnormal_margin_squared_falsely_separates_while_unsquared_keeps_touch':
            same(sub_m2, 2.0**-1074) and same(sub_gap2, 2.0**-574)
            and z3.is_true(z3.simplify(z3.fpGT(sub_g2, sub_gap2)))
            and sub_gap <= sub_margin * len_sub,
        'subnormal_2d_box_dist_sqr_falsely_prunes_while_scaled_norm_keeps_touch':
            same(box_dist2, 2.0 * 2.0**-1074)
            and z3.is_true(z3.simplify(z3.fpGT(box_dist2, sub_m2)))
            and d_xy * math.sqrt(2.0) <= sub_margin,
        'huge_margin_squared_overflows_while_unsquared_preserves_separation':
            same(m2_l2_over, math.inf) and same(unsquared_lim_over, 2.0**348)
            and gap_outside > huge_margin * len_small,
        'subnormal_direction_reciprocal_overflows_while_direct_division_is_exact':
            same(inv_sub, math.inf) and same(mul_overflow, math.inf) and same(direct_div, 0.5),
        'utm_box_expansion_rounds_inward_while_nextafter_encloses_exact_difference':
            same(rounded_sub, y0 - ulp)
            and Fraction(y0 - ulp) > Fraction(y0) - Fraction(r_utm)
            and Fraction(widened_sub) <= Fraction(y0) - Fraction(r_utm),
        'three_rounding_clip_exceeds_one_ulp_while_per_step_widening_keeps_hit':
            old_ta_y > old_tb_x and new_ta_y <= new_tb_x,
    }
    witnesses = {
        'tiny_margin_underflow': {
            'l2': l2_large, 'margin': tiny_margin, 'gap': gap_inside,
            'unsquared_limit': tiny_margin * len_large,
        },
        'subnormal_margin_squared': {
            'l2': l2_sub, 'margin': sub_margin, 'gap': sub_gap,
            'unsquared_limit': sub_margin * len_sub,
        },
        'huge_margin_overflow': {
            'l2': l2_small, 'margin': huge_margin, 'gap': gap_outside,
            'unsquared_limit': huge_margin * len_small,
        },
        'subnormal_direction': {'offset': h, 'dir': sub_dir, 'exact_t': 0.5},
        'utm_box_expansion': {
            'y0': y0, 'r': r_utm, 'rounded': y0 - r_utm, 'widened_down': widened_sub,
        },
        'three_rounding_clip': {
            'old_ta_y': old_ta_y, 'old_tb_x': old_tb_x, 'new_ta_y': new_ta_y, 'new_tb_x': new_tb_x,
        },
    }
    return checks, witnesses


def run(timeout_ms=8000):
    source_contract(SOURCE, ANCHORS)
    rows = (face_projection_obligations(timeout_ms)
            + clip_interval_obligations(timeout_ms)
            + gap_exceeds_obligations(timeout_ms))
    replays, witnesses = replay_fp()
    result = report(rows, replays=replays, witnesses=witnesses)
    result['passed'] &= all(replays.values())
    return result


if __name__ == '__main__':
    raise SystemExit(main(run))
