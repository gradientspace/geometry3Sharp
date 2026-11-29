"""Local AlphaSizeField obligations and binary64 replays.

Every real-arithmetic obligation (the reach one is a lemma in exact reals) reads the C# constant or expression it is about from the source (the reach radius, the
reach guard, the thinning cube size, ThinIndexLimit, the margin factor of BoxDistanceLower, the operators of the pruning bound)
and runs again on a mutated copy of that text, which must make it satisfiable (the control next to each unsat row).
The binary64 steps are modelled with the standard model fl(a op b) = (a op b)(1 +- u), u = 2^-53, plus the absolute error
of subnormal squares (below), and the solved claims are:
  reach cutoff, thinning perturbation and cube separation, ThinIndexLimit vs the binary64 neighbour spacing,
  BoxDistanceLower <= the computed distance of any sample in the box (plain and scaled SafeDistance on both sides),
  the pruning step (lower >= best implies no sample in the cell improves best) in binary64.
The scaled SafeDistance model is relative only: subnormal outputs are not modelled (BoxDistanceLower has the trailing Down for them).
The 3-bit exponent, 4-bit significand run of the pruning lemma only illustrates it; the binary64 proof rests on the IEEE round-to-nearest monotonicity of + and *.
Assumptions (not C# code here): the callers keep alphaJ >= alphaMin (MeshTetrahedralization clamps aj to aMin); ExactInterval.Down(v) <= v
for the rounded gap; fl is monotone (IEEE). Not modelled and not pinned: the query window (TryQueryKey, clamp, the > 16 cell full scan),
the NaN guards; AlphaSizeFieldBoundsTests and TetMeshLocalAlphaTests cover them.
"""
from fractions import Fraction
import math
import re

import z3

from check_pilot_obligations import ROOT, check_expr, main, normalize, report, source_contract

SOURCE = 'mesh_ops/AlphaSizeField.cs'
ANCHORS = [
    ('const double MinNormal', 'const double QueryIndexLimit',
     '8cbbcbef9e11a575d9be8e7a484a494d84a78b7296bf0ce835509e449803ddfa'),
    ('hasReach = alpha0 > alphaMin', 'cell = radius / 2;',
     'e137ba1a045822e2f6895d5a748dc0729bc4f92cf99aca144a6f17a4c00f8237'),
    ('double h = alphaMin', 'var keep = new List<int>',
     '47f8dec6f6e69ff4b5f982a8ee17ce62093171ac85d8e022a67030ed76d4e25e'),
    ('static bool FitsIndex(', 'bool TryQueryKey(',
     '11b6f569080bfc1c2d3dccb774044b7e02a461019e543e655c9b36a8c040c368'),
    ('internal static double SafeDistance(', 'public double At(Vector3d x)',
     '980714c776be498f85d08cb06144cdc1d347ca40b086e7aa50b502052ede1c65'),
    ('void VisitItems(', 'public static Vector3d[] Samples(',
     '23b1ee48f530fedbb6fa0993043084e5a7bd35fa361c3b74299a33c36e7c4724'),
]

U = Fraction(1, 2**53)
EPS = Fraction(1, 2**52)
MIN_NORMAL = Fraction(2) ** -1022
SUB_ABS = Fraction(1, 2**1075)     # half the spacing of the subnormals: the absolute error of a rounded square below 2^-1022


def read_source(text=None):
    return text if text is not None else (ROOT / SOURCE).read_text(encoding='utf-8-sig')


def cs_expr(text, names):
    """A C# arithmetic or comparison expression as z3 terms; numbers are exact reals, MathUtil.Epsilon is 2^-52."""
    text = text.replace('MathUtil.Epsilon', 'EPS_')
    text = re.sub(r'(?<![\w.])(\d+\.\d+(?:e[+-]?\d+)?|\d+)(?![\w.])', lambda m: f'N_("{m.group(1)}")', text)
    env = dict(names, N_=lambda s: z3.RealVal(str(Fraction(s))), EPS_=z3.RealVal(str(EPS)))
    return eval(text, {'__builtins__': {}}, env)


def parse(text):
    """The C# fragments the obligations are about."""
    def find(pattern, what):
        m = re.search(pattern, text, re.S)
        if not m:
            raise ValueError(f'{SOURCE}: {what} not found')
        return m.group(1)
    return dict(
        has_reach=find(r'hasReach = (.+?);', 'hasReach'),
        radius=find(r'radius = hasReach \? (.+?) : 0;', 'radius'),
        h=find(r'double h = (.+?);', 'thinning cube size'),
        thin_limit=find(r'const double ThinIndexLimit = ([0-9.e+]+);', 'ThinIndexLimit'),
        margin=find(r'ExactInterval\.Down\(d \* \((.+?)\)\)', 'margin factor of BoxDistanceLower'),
        gap_round=find(r'double dx = Math\.Max\(0, ExactInterval\.(\w+)\(Math\.Max\(bmin\.x', 'gap rounding of BoxDistanceLower'),
        lower=re.search(r'double lower = ExactInterval\.Down\(minAlpha (\S+) ExactInterval\.Down\(slope (\S+) boxDist\)\);', text).groups(),
    )


def reach_obligations(text, timeout_ms, suffix=''):
    f = parse(text)
    a0, a_min, a_m, slope, dist = z3.Reals('alpha0 alpha_min alpha_m slope dist')
    names = dict(alpha0=a0, alphaMin=a_min, slope=slope)
    guard = z3.And(*[cs_expr(part, names) for part in f['has_reach'].split('&&')])
    radius = cs_expr(f['radius'], names)
    premises = [guard, a_min > 0, a_m >= a_min, dist > radius]
    return premises, a_m + slope * dist < a0


def thinning_obligation(text):
    f = parse(text)
    a_min, slope, a_j, a_k, dj, dk = z3.Reals('alpha_min slope alpha_j alpha_k dist_j dist_k')
    names = dict(alphaMin=a_min)
    h = cs_expr(f['h'], names)
    px, py, pz, qx, qy, qz = z3.Reals('px py pz qx qy qz')
    nx, ny, nz = z3.Ints('nx ny nz')
    cube = []
    for p, q, n in ((px, qx, nx), (py, qy, ny), (pz, qz, nz)):
        cube += [z3.ToReal(n) * h <= p, p < (z3.ToReal(n) + 1) * h, z3.ToReal(n) * h <= q, q < (z3.ToReal(n) + 1) * h]
    djk = z3.Real('dist_jk')
    # |x - p_k| <= |x - p_j| + |p_k - p_j|, the kept sample is the one with the smaller alpha
    premises = cube + [a_min > 0, slope > 0, a_k <= a_j, dj >= 0, dk >= 0, djk >= 0,
                       djk * djk == (px - qx) ** 2 + (py - qy) ** 2 + (pz - qz) ** 2, dk <= dj + djk]
    delta = (a_k + slope * dk) - (a_j + slope * dj)
    half = a_min / 2
    return premises, z3.And(delta > 0, delta * delta > 3 * slope * slope * half * half)


def wide_index_obligation(text):
    f = parse(text)
    h, mag, gap = z3.Reals('h coord_mag neighbor_gap')
    limit = cs_expr(f['thin_limit'], {})
    # |floor(p / h)| > ThinIndexLimit means |p| > limit * h; the spacing of binary64 at p is at least |p| 2^-53
    premises = [h > 0, mag > limit * h, 2**53 * gap >= mag, gap > 0]
    return premises, gap <= h


def gap_squares_obligation(text):
    """The rounded gaps c_i satisfy 0 <= c_i <= g_i <= t_i (g_i the true gap to the box, t_i = |p_i - x_i| of a sample in it), so S <= T (unsat).
    The code squares fl(p_i - x_i), not t_i: c_i <= fl(g_i) <= |fl(t_i)| by the monotonicity of RN, and the sample model below also charges the
    rounding of the difference (conservative)."""
    f = parse(text)
    c = z3.Reals('c0 c1 c2')
    g = z3.Reals('g0 g1 g2')
    t = z3.Reals('t0 t1 t2')
    prem = []
    for ci, gi, ti in zip(c, g, t):
        prem += [0 <= ci, gi <= ti, 0 <= gi]
        prem += [ci <= gi] if f['gap_round'] == 'Down' else [ci >= gi]
    return prem, sum(ci * ci for ci in c) > sum(ti * ti for ti in t)


def box_bound_obligation(text, box_path, sample_path):
    """BoxDistanceLower^2 > the squared computed distance of a sample in the box (must be unsat). S <= T from gap_squares_obligation."""
    f = parse(text)
    factor = cs_expr(f['margin'], {})
    up = lambda k: z3.RealVal(str((1 + U) ** k))
    dn = lambda k: z3.RealVal(str((1 - U) ** k))
    tiny = z3.RealVal(str(Fraction(1, 2**1073)))
    S, T = z3.Reals('S T')
    prem = [0 <= S, S <= T]
    bd2, d2c = z3.Reals('bd_sq d2_box')
    ds2, d2s = z3.Reals('dist_sample_sq d2_sample')
    min_normal = z3.RealVal(str(MIN_NORMAL))
    sub = z3.RealVal(str(3 * SUB_ABS))
    if box_path == 'plain':
        prem += [d2c >= min_normal, d2c <= up(5) * S + sub, bd2 <= factor * factor * up(2) * d2c]
    else:
        prem += [bd2 <= factor * factor * up(9) * (1 + tiny) * S]
    if sample_path == 'plain':
        prem += [d2s >= min_normal, d2s >= dn(5) * T - sub, d2s <= up(5) * T + sub, ds2 == dn(2) * d2s]
    else:
        prem += [ds2 == dn(11) * (1 - tiny) * T]
    return prem, bd2 > ds2


def prune_fp_obligation(text):
    """lower >= best, bd <= dist, alpha >= minAlpha: no sample of the cell has a computed value below the cell's bound (unsat).
    Down(v) <= v is assumed, so lower <= fl(minAlpha + fl(slope * bd)) and the claim is the monotonicity of the code's two operations;
    Z3 cannot decide binary64 multiplication, so the lemma is solved in a 3-bit exponent, 4-bit significand RNE format
    (monotone rounding does not depend on the format)."""
    f = parse(text)
    fmt, rnd = z3.FPSort(3, 4), z3.RNE()
    op = {'+': z3.fpAdd, '-': z3.fpSub, '*': z3.fpMul}
    add_op, mul_op = op[f['lower'][0]], op[f['lower'][1]]
    alpha, min_alpha, slope, bd, dist = z3.FPs('alpha min_alpha slope bd dist', fmt)
    zero = z3.FPVal(0.0, fmt)
    fin = lambda x: z3.And(z3.Not(z3.fpIsNaN(x)), z3.Not(z3.fpIsInf(x)))
    premises = [fin(alpha), fin(min_alpha), fin(slope), fin(bd), fin(dist),
                z3.fpGEQ(min_alpha, zero), z3.fpGEQ(slope, zero), z3.fpGEQ(bd, zero),
                z3.fpLEQ(min_alpha, alpha), z3.fpLEQ(bd, dist)]
    inner_cell = mul_op(rnd, slope, bd)
    inner_sample = mul_op(rnd, slope, dist)
    return premises, z3.fpLT(add_op(rnd, alpha, inner_sample), add_op(rnd, min_alpha, inner_cell))


def run_pair(name, build, mutants, timeout_ms, logic='QF_NRA'):
    """The unsat obligation on the source and, for each mutated copy of the source text, a sat control."""
    rows = []
    original = read_source()
    premises, claim = build(original)
    rows.append(check_expr(name, premises, claim, 'unsat', timeout_ms, logic))
    for label, before, after in mutants:
        if before not in original:
            raise ValueError(f'{SOURCE}: mutation anchor not found: {before}')
        altered = original.replace(before, after, 1)
        premises, claim = build(altered)
        rows.append(check_expr(f'{name}__control_{label}', premises, claim, 'sat', timeout_ms, logic))
    return rows


def reach_and_pruning_obligations(timeout_ms):
    rows = []
    rows += run_pair('lemma_sample_beyond_reach_cannot_improve_alpha0', lambda text: reach_obligations(text, timeout_ms),
                     [('radius_halved', '(alpha0 - alphaMin) / slope : 0', '(alpha0 - alphaMin) / (2 * slope) : 0'),
                      ('guard_without_slope', 'hasReach = alpha0 > alphaMin && slope > 0;', 'hasReach = alpha0 > alphaMin;')],
                     timeout_ms)
    rows += run_pair('rounded_down_gaps_have_sum_of_squares_below_the_sample_sum', gap_squares_obligation,
                     [('gap_rounded_up', 'double dx = Math.Max(0, ExactInterval.Down(', 'double dx = Math.Max(0, ExactInterval.Up(')], timeout_ms)
    for box in ('plain', 'scaled'):
        for sample in ('plain', 'scaled'):
            premises, _ = box_bound_obligation(read_source(), box, sample)
            S = z3.Real('S')
            rows.append(check_expr(f'box_lower_bound_premises_reachable_{box}_box_{sample}_sample', premises, S > 0, 'sat', timeout_ms, 'QF_LRA'))
            rows += run_pair(f'box_lower_bound_below_sample_distance_{box}_box_{sample}_sample',
                             lambda text, b=box, s=sample: box_bound_obligation(text, b, s),
                             [('margin_removed', '(1.0 - 8 * MathUtil.Epsilon)', '(1.0)')], timeout_ms, 'QF_LRA')
    rows += run_pair('pruned_cell_cannot_hold_a_better_sample_rne_3x4_model', prune_fp_obligation,
                     [('subtract', 'minAlpha + ExactInterval.Down(slope * boxDist)', 'minAlpha - ExactInterval.Down(slope * boxDist)')],
                     timeout_ms, None)
    return rows


def thinning_obligations(timeout_ms):
    rows = run_pair('thinning_perturbation_below_sqrt3_half_alpha_min_slope', thinning_obligation,
                    [('cube_side_alpha_min', 'double h = alphaMin / 2;', 'double h = alphaMin;')], timeout_ms)
    rows += run_pair('thin_index_beyond_limit_separates_distinct_coordinates', wide_index_obligation,
                     [('limit_below_2_53', 'const double ThinIndexLimit = 9e18;', 'const double ThinIndexLimit = 1e15;')], timeout_ms, 'QF_NRA')
    return rows


def fp_safe_distance(dx, dy, dz, f64, rnd):
    """SafeDistance as Z3 floating point terms evaluated on constants (the branches follow the C# code)."""
    fp = lambda x: z3.FPVal(x, f64)
    ev = lambda e: z3.simplify(e)
    true = lambda e: z3.is_true(z3.simplify(e))
    d2 = ev(z3.fpAdd(rnd, z3.fpAdd(rnd, z3.fpMul(rnd, dx, dx), z3.fpMul(rnd, dy, dy)), z3.fpMul(rnd, dz, dz)))
    if true(z3.fpGEQ(d2, fp(2.0**-1022))) and not true(z3.fpIsInf(d2)):
        return ev(z3.fpSqrt(rnd, d2))
    ab = lambda x: z3.fpAbs(x)
    m = ev(z3.If(z3.fpGEQ(ab(dx), ab(dy)), ab(dx), ab(dy)))
    m = ev(z3.If(z3.fpGEQ(m, ab(dz)), m, ab(dz)))
    sx, sy, sz = (ev(z3.fpDiv(rnd, v, m)) for v in (dx, dy, dz))
    s = ev(z3.fpAdd(rnd, z3.fpAdd(rnd, z3.fpMul(rnd, sx, sx), z3.fpMul(rnd, sy, sy)), z3.fpMul(rnd, sz, sz)))
    return ev(z3.fpMul(rnd, m, z3.fpSqrt(rnd, s)))


def replay_fp(text=None):
    text = read_source(text)
    f64, rnd = z3.Float64(), z3.RNE()
    fp = lambda x: z3.FPVal(x, f64)
    same = lambda expr, value: z3.is_true(z3.simplify(z3.fpEQ(expr, fp(value))))
    limit = float(Fraction(parse(text)['thin_limit']))

    def close(expr, expected):
        value = z3.simplify(z3.fpToReal(expr)).as_fraction()
        return abs(value - Fraction(expected)) <= Fraction(expected) * Fraction(1, 10**14)

    # 1. Wide thinning index: 2^58 / 2^-5 = 2^63 exceeds ThinIndexLimit and the Int64 range, so the sample takes the exact-bits key.
    x_wide, h = 2.0**58, 2.0**-5
    wide_idx = z3.fpDiv(rnd, fp(x_wide), fp(h))

    # 2. Subnormal r^2 in 2D: r^2 rounds down to 2^-1074 while dx^2 + dy^2 = 2 * 2^-1074 (the old d2 <= r2 test skips the sample);
    #    the code takes SafeDistance(diff) <= radius there.
    r_sub = math.sqrt(1.499) * 2.0**-537
    r_sub2 = z3.fpMul(rnd, fp(r_sub), fp(r_sub))
    d_xy = 0.6 * r_sub
    d_xy2 = z3.fpMul(rnd, fp(d_xy), fp(d_xy))
    sum_d2 = z3.fpAdd(rnd, d_xy2, d_xy2)
    dist_sub = fp_safe_distance(fp(d_xy), fp(d_xy), fp(0.0), f64, rnd)

    # 3. Huge radius: r^2 and d^2 overflow to +inf; SafeDistance stays finite and below the radius.
    r_huge = 2.0**600
    d_huge = 0.5 * r_huge
    r_huge2 = z3.fpMul(rnd, fp(r_huge), fp(r_huge))
    d_huge2 = z3.fpMul(rnd, fp(d_huge), fp(d_huge))
    dist_huge = fp_safe_distance(fp(d_huge), fp(0.0), fp(0.0), f64, rnd)

    # 4. Normal radius, tiny sample distance: the plain sqrt of the subnormal d2 loses the distance, SafeDistance keeps it.
    d_tiny = 0.85 * 2.0**-537
    tiny2 = z3.fpMul(rnd, fp(d_tiny), fp(d_tiny))
    plain_tiny = z3.simplify(z3.fpSqrt(rnd, z3.fpAdd(rnd, tiny2, tiny2)))     # the old Math.Sqrt(d2)
    dist_tiny = fp_safe_distance(fp(d_tiny), fp(d_tiny), fp(0.0), f64, rnd)

    checks = {
        'wide_thinning_index_exceeds_thin_index_limit_and_int64_range':
            same(wide_idx, 2.0**63) and x_wide / h > limit and x_wide / h >= 2**63,
        'subnormal_radius_squared_old_test_skips_inside_sample_safe_distance_keeps_it':
            same(r_sub2, 2.0**-1074) and same(sum_d2, 2.0 * 2.0**-1074)
            and z3.is_true(z3.simplify(z3.fpGT(sum_d2, r_sub2)))
            and 2 * Fraction(d_xy) ** 2 < Fraction(r_sub) ** 2
            and z3.is_true(z3.simplify(z3.fpLEQ(dist_sub, fp(r_sub))))
            and close(dist_sub, d_xy * math.sqrt(2.0)),
        'huge_radius_distance_squared_overflows_safe_distance_stays_finite_and_below_radius':
            same(r_huge2, math.inf) and same(d_huge2, math.inf) and same(dist_huge, d_huge),
        'tiny_distance_plain_sqrt_of_subnormal_d2_is_17_percent_off_safe_distance_keeps_it':
            same(tiny2, 2.0**-1074) and not close(plain_tiny, d_tiny * math.sqrt(2.0)) and close(dist_tiny, d_tiny * math.sqrt(2.0)),
    }
    witnesses = {
        'wide_thinning': {'x': x_wide, 'h': h, 'index': x_wide / h},
        'subnormal_radius': {'r': r_sub, 'dx': d_xy, 'true_dist': d_xy * math.sqrt(2.0)},
        'huge_radius': {'r': r_huge, 'd': d_huge},
        'tiny_distance': {'d': d_tiny},
    }
    return checks, witnesses


def run(timeout_ms=8000):
    source_contract(SOURCE, ANCHORS)
    rows = reach_and_pruning_obligations(timeout_ms) + thinning_obligations(timeout_ms)
    replays, witnesses = replay_fp()
    result = report(rows, replays=replays, witnesses=witnesses)
    result['passed'] &= all(replays.values())
    return result


if __name__ == '__main__':
    raise SystemExit(main(run))
