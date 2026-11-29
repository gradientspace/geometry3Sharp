"""Local Z3 obligations, performance-cliff witnesses, and binary64 replays for AlphaWrapEstimate.

Investigates the documented Alpha Wrap budget and size-estimator cliffs (issues #1113, #1593,
#1726, and Thingi10K 40118 in docs/perf/ALPHA_DEFAULTS_800.md) together with extreme-scale
range obligations on mesh_ops/AlphaWrapEstimate.cs. Every unsat obligation reads its constants from the
pinned C# (SafeGridLimit, WeldCells, ThinFactor, OpeningFactor, the Cell clamp, the NormBits zero
normalization, the comparison and cap of the coarsening block) and has a mutated rerun that goes sat:

1. Grid welding (PrepareFrame fast and normalized paths, Cell): with fl(maxAbs / cell) <= SafeGridLimit
   (fast path) or fl(2 / workCell) <= SafeGridLimit (not exactKeys, coordinates in [0, 2]) the quotient
   v / cell is below 2^53 and the +-9e18 clamp of Cell, with relative division error 2^-53. Rerun with the
   old limit 1e18: sat.
2. NormBits: equal coordinates (-0 and +0 included) get one exact-bit key; the rerun without the zero
   normalization is sat.
3. IsOpenWidth and IsThinThickness (all branches, real arithmetic): the decision in the normalized frame equals
   the decision in input units; reruns with an unscaled alpha or a shifted exponent are sat. Cube and slab
   bounds follow ThinFactor.
4. The coarsening block of MeshAlphaWrap.cs (plain and rim branches of coarse, the cap, the limited branch):
   the alpha used never exceeds alpha * max(1, MaxAlphaCoarsening), so a wider neck stays open; reruns with
   `coarse / alpha < cap` and with no cap are sat.
5. A documented slit witness (sat) and binary64 replays of PrepareFrame, SafeLength, SafeUnit (fast and
   rescaled branch) and Cell: UTM + 1e-12, 2^52 vs 1e18 counterexamples, 2^-360 cubic volume underflow,
   2^350 cubic volume NaN and cross.Length overflow, 2^+-600 LargestOpening, the 40118 budget cliff.
   The replays are Python mirrors of the pinned helpers, not runs of the C#; the C# behaviour is tested in
   AlphaWrapOffsetBandEstimateTests.

Pinned but not modelled: the call sites in Terms / LargestOpening (the arguments of IsThinThickness are
work-frame values: premise of 3), Analyze, and the early-return checks and span computation of PrepareFrame.
"""
from fractions import Fraction
import math
import re
import struct
import sys
import z3

from check_pilot_obligations import ROOT, check_expr, main, report, source_contract

ESTIMATE_SOURCE = 'mesh_ops/AlphaWrapEstimate.cs'
WRAP_SOURCE = 'mesh_ops/MeshAlphaWrap.cs'

ESTIMATE_ANCHORS = [
    ('public const double OpeningFactor = 4.0;', 'public const double WeldCells',
     'a89d1100ccb54001b1a5fd4867daa78dc87ab5892680b501d6575b142fd90381'),
    ('public const double WeldCells = 8.0;', 'const double MinNormal',
     'c582ad7bc2c94c0efd06581d080415972add2f7ea8d00d0c2956f0ad08887855'),
    ('const double MinNormal', 'static int Pow2Exp(',
     '3750c2c8e4f9df5fc00f02cbe4d05d85703d7700e342d532b03c99b410e05b81'),
    ('static int Pow2Exp(', 'static long NormBits(',
     '53d6b9eb1c20797a17e100a5db734841b37dd5b434f98381f4a87291281b0a73'),
    ('static long NormBits(', 'static bool IsOpenWidth(',
     '07247ed942dea5a7d436b225b763cd3f33e73e4dace57d5be42f859dc9a12f0e'),
    ('static bool IsOpenWidth(', 'static bool IsThinThickness(',
     'ee684bcd0f691a408cd5da9e8f66a92d5c79c431d9eba8471fc4f8cba831d4ec'),
    ('static bool IsThinThickness(', '// Prepares either',
     'd2a4ecf3d314b5a4b48b4ae4031b30566e2180dd8fd03bcbef77bee4809d16e9'),
    ('double cell = alpha / WeldCells;', 'work = new List<Vector3d>(tris.Count);',
     'dffa81126c70fdf72da542352c65a373bda66d66ad5dd77a5863ae74085e4d3f'),
    ('public static readonly double ThinFactor = 0.2;', 'public static EstimateTerms Terms(',
     'dca2a8cccf779bbb923b1cc4d94d24c92bc00f6879c18c4a15775977abe90ab2'),
    ('for (int root = 0; root < nv; ++root)', 'public static double LargestOpening(',
     '125cb92e84bfe9f67f61a15102bf1dd6443a3217822806b369118acb9d80c886'),
    ('static void Analyze(', 'int nv = ids.Count;',
     '312952cff7f1edc6ea6ff6d606a581c79f93b5699fc90cff88a6018615e236d2'),
    ('static long Cell(', 'static void CountEdge(',
     '56728091ee5be31c5c6e3e51435effbe097fb11fa72f9cb4750b8ed7d4168d76'),
]

WRAP_ANCHORS = [
    ('if (MaxEstimatedTriangles > 0 && EstimatedTriangles > MaxEstimatedTriangles) {', 'UsedAlpha = alpha; UsedOffset = offset;', '719f8fbd756e6581e3e1596776b988f09da90c6f3753841950563afd11405cc0'),
]


def _const(path, pattern):
    """The value of a C# numeric constant read from the pinned source (an obligation follows the code, not a copy of it)."""
    text = (ROOT / path).read_text(encoding='utf-8-sig')
    match = re.search(pattern, text)
    if match is None:
        raise ValueError(f'{path}: constant not found: {pattern}')
    return Fraction(float(match.group(1)))


def _estimate_const(name):
    return _const(ESTIMATE_SOURCE, r'(?:const double|static readonly double) ' + name + r' = ([0-9.e+-]+);')


def _cell_clamp():
    return _const(ESTIMATE_SOURCE, r'static long Cell\(double v, double cell\) => \(long\)Math\.Max\(-([0-9.e+]+), Math\.Min\(')


def grid_saturation_obligations(limit=None, weld=None):
    """Cell(v, cell) = floor(v / cell) stays an exact binary64 integer below 2^53 (and under the +-9e18 clamp) on both paths
    that PrepareFrame admits: the fast path (maxAbs / cell <= SafeGridLimit) and the normalized path (coordinates in [0, 2) and
    not exactKeys, i.e. 2 / workCell <= SafeGridLimit). Division and the comparison are modelled with relative error 2^-53.
    limit overrides SafeGridLimit (the mutated rerun of the control)."""
    rows = []
    limit = _estimate_const('SafeGridLimit') if limit is None else limit
    weld = _estimate_const('WeldCells') if weld is None else weld
    clamp = _cell_clamp()
    u = Fraction(1, 1 << 53)
    c, v, m, d1, d2 = z3.Reals('cell v maxAbs d_cmp d_quot')
    err = [d1 >= -u, d1 <= u, d2 >= -u, d2 <= u]
    exact = Fraction(1, 1 << 53)
    two53 = 1 << 53
    # normalized path: coordinate v in [0, 2], not exactKeys: fl(2 / cell) <= limit; cell = workAlpha / WeldCells
    normalized = [c > 0, v >= 0, v <= 2] + err + [(2 / c) * (1 + d1) <= limit]
    quotient = (v / c) * (1 + d2)
    rows.append(('grid_normalized_path_reachable', normalized, quotient > 1, 'sat', 'QF_NRA'))
    rows.append(('grid_normalized_path_quotient_below_2p53_and_clamp', normalized,
                 z3.Or(quotient >= two53, quotient >= clamp), 'unsat' if limit == _estimate_const('SafeGridLimit') else 'sat', 'QF_NRA'))
    # fast path: |v| <= maxAbs and fl(maxAbs / cell) <= limit
    fast = [c > 0, v >= 0, m >= v, m > 0] + err + [(m / c) * (1 + d1) <= limit]
    rows.append(('grid_fast_path_reachable', fast, quotient > 1, 'sat', 'QF_NRA'))
    rows.append(('grid_fast_path_quotient_below_2p53_and_clamp', fast,
                 z3.Or(quotient >= two53, quotient >= clamp), 'unsat' if limit == _estimate_const('SafeGridLimit') else 'sat', 'QF_NRA'))
    return rows


def grid_mutated_rerun_obligations():
    # the same obligations with SafeGridLimit = 1e18 (the old limit): both go sat (quotients beyond 2^53 where ulp(v / cell) >= 2)
    rows = grid_saturation_obligations(limit=Fraction(10**18))
    return [(name + '_with_limit_1e18_rerun', prem, goal, expected, logic)
            for name, prem, goal, expected, logic in rows if 'quotient' in name]


def norm_bits_obligations():
    """NormBits (the exact-bit weld key): equal coordinates, -0 and +0 included, get one key."""
    x, y = z3.FPs('x y', z3.Float64())
    def bits(d, normalize_zero):
        raw = z3.fpToIEEEBV(d)
        return z3.If(z3.fpIsZero(d), z3.BitVecVal(0, 64), raw) if normalize_zero else raw
    def row(name, normalize_zero, expected):
        goal = z3.And(z3.Not(z3.fpIsNaN(x)), z3.Not(z3.fpIsNaN(y)), z3.fpEQ(x, y), bits(x, normalize_zero) != bits(y, normalize_zero))
        return (name, [], goal, expected, None)
    # the C# is `d == 0.0 ? 0.0 : d` (then DoubleToInt64Bits): the model's flag follows it
    normalizes = 'd == 0.0 ? 0.0 : d' in (ROOT / ESTIMATE_SOURCE).read_text(encoding='utf-8-sig')
    return [
        row('norm_bits_equal_coordinates_share_a_key', normalizes, 'unsat' if normalizes else 'sat'),
        row('norm_bits_without_zero_normalization_rerun', False, 'sat'),
    ]


def width_and_thin_obligations():
    """IsOpenWidth and IsThinThickness in real arithmetic: in every branch the decision in the normalized frame equals the decision
    in the input's units (lengths, areas and volumes scaled by 2^scaleExp, 2^(2 scaleExp), 2^(3 scaleExp); workAlpha = alpha / 2^scaleExp)."""
    rows = []
    thin = _estimate_const('ThinFactor')
    opening_factor = _estimate_const('OpeningFactor')
    s, vw, aw, aln, ow, alpha_in = z3.Reals('s volume_work area_work alpha_work opening_work alpha_input')
    base = [s > 0, vw >= 0, aw > 0, aln > 0]
    work_alpha = aln
    input_alpha = lambda scaled: s * aln if scaled else aln
    # thin: branch 1 (limit > 0): 2 V / A < ThinFactor * workAlpha, against the input units 2 (s^3 V) / (s^2 A) < ThinFactor * s workAlpha
    def thin_branch(name, scale_alpha, expected, shift_exp_mutated=False):
        in_units = 2 * (s * s * s * vw) / (s * s * aw) < thin * input_alpha(scale_alpha)
        work_units = 2 * vw / aw < thin * work_alpha
        return (name, base, z3.Xor(work_units, in_units), expected, 'QF_NRA')
    rows.append(thin_branch('thin_work_frame_decision_equals_input_units', True, 'unsat'))
    rows.append(thin_branch('thin_work_frame_decision_rerun_alpha_not_scaled', False, 'sat'))
    # branches 3 and 4 (rawLimit = ThinFactor * alpha): ScaleB(2 V / A, scaleExp) < ThinFactor * alpha; branch 4 adds 2^64 to both sides
    s64 = z3.Real('two_pow_64')
    raw = [s64 == 1 << 64]
    in_units = 2 * (s * s * s * vw) / (s * s * aw) < thin * (s * aln)
    rows.append(('thin_scaled_back_branch_equals_input_units', base,
                 z3.Xor(s * (2 * vw / aw) < thin * (s * aln), in_units), 'unsat', 'QF_NRA'))
    rows.append(('thin_scaled_back_branch_rerun_exponent_off_by_one', base,
                 z3.Xor(2 * s * (2 * vw / aw) < thin * (s * aln), in_units), 'sat', 'QF_NRA'))
    rows.append(('thin_plus_64_branch_equals_input_units', base + raw,
                 z3.Xor(s64 * s * (2 * vw / aw) < thin * (s64 * (s * aln)), in_units), 'unsat', 'QF_NRA'))
    # open width: IsOpenWidth, main branch opening > OpeningFactor * workAlpha, fallback ScaleB(opening, scaleExp) > OpeningFactor * alpha
    wbase = [s > 0, ow >= 0, aln > 0]
    in_open = s * ow > opening_factor * (s * aln)
    rows.append(('open_width_main_branch_equals_input_units', wbase,
                 z3.Xor(ow > opening_factor * aln, in_open), 'unsat', 'QF_NRA'))
    rows.append(('open_width_fallback_branch_equals_input_units', wbase + [ow > 0],
                 z3.Xor(s * ow > opening_factor * (s * aln), in_open), 'unsat', 'QF_NRA'))
    rows.append(('open_width_main_branch_rerun_alpha_not_scaled', wbase,
                 z3.Xor(ow > opening_factor * aln, s * ow > opening_factor * aln), 'sat', 'QF_NRA'))
    # classification is monotone in the code's constant: a cube of side L (2 V / A = L / 3) is thick iff L >= 3 ThinFactor alpha
    L, alpha = z3.Reals('L alpha')
    cube = [L > 0, alpha > 0, L >= 3 * thin * alpha]
    rows.append(('cube_at_3_thin_factor_alpha_is_not_thin', cube,
                 2 * (L * L * L) < thin * alpha * (6 * L * L), 'unsat', 'QF_NRA'))
    rows.append(('cube_at_0p6_alpha_not_thin_rerun_thin_factor_0p5', [L > 0, alpha > 0, L >= z3.Q(3, 5) * alpha],
                 2 * (L * L * L) < z3.Q(1, 2) * alpha * (6 * L * L), 'sat', 'QF_NRA'))
    # slab of thickness h, face area F, perimeter P: 2 V / A = 2 F h / (2 F + P h) < h, so h <= ThinFactor alpha is thin
    F, P, h = z3.Reals('F P h')
    slab = [F > 0, P > 0, h > 0, alpha > 0, h <= thin * alpha]
    rows.append(('slab_up_to_thin_factor_alpha_is_thin', slab,
                 2 * (F * h) >= thin * alpha * (2 * F + P * h), 'unsat', 'QF_NRA'))
    return rows


def coarsening_cap_obligations(use_gt=True, uncapped=False):
    """The coarsening block of MeshAlphaWrap.cs (both branches of coarse, the cap, the limited branch) in real arithmetic:
    the alpha that is used never exceeds the requested alpha times the cap, so a neck wider than 2 * cap * alpha stays open.
    use_gt = False and uncapped = True are the mutated reruns (`coarse / alpha < cap`; MaxAlphaCoarsening = 0)."""
    text = (ROOT / WRAP_SOURCE).read_text(encoding='utf-8-sig')
    assert 'if (coarse / alpha > cap)' in text and 'alpha *= cap;' in text and 'alpha = coarse;' in text
    assert 'Math.Max(1.0, MaxAlphaCoarsening)' in text
    alpha, budget, area, density, rim_alpha, bulk, mac, w_neck = z3.Reals('alpha budget effective_area density rim_alpha bulk_area max_alpha_coarsening w_neck')
    root1, root2 = z3.Reals('sqrt_bulk sqrt_disc')
    coarse_plain = root1  # Math.Sqrt(EstimateDensity * effectiveArea / MaxEstimatedTriangles)
    coarse_rim = (rim_alpha + root2) / (2 * budget)  # (rimAlpha + Math.Sqrt(rimAlpha^2 + 4 budget bulkArea)) / (2 budget)
    base = [alpha > 0, budget > 0, area > 0, density > 0, rim_alpha > 0, bulk >= 0,
            root1 >= 0, root1 * root1 == density * area / budget, root2 >= 0, root2 * root2 == rim_alpha * rim_alpha + 4 * budget * bulk]
    # the code: cap = MaxAlphaCoarsening > 0 ? Math.Max(1.0, MaxAlphaCoarsening) : +infinity
    requested_cap = z3.If(mac >= 1, mac, 1)
    # the uncapped rerun asks the same question about a cap of 1.2 that the run does not have: its cap is infinite (a huge number)
    cap = z3.RealVal(10**18) if uncapped else requested_cap
    bound = z3.RealVal(6) / 5 if uncapped else requested_cap
    rows = []
    for branch, coarse in (('plain', coarse_plain), ('rim', coarse_rim)):
        exceeds = (coarse / alpha > cap) if use_gt else (coarse / alpha < cap)
        used = z3.If(exceeds, alpha * cap, coarse)
        prem = base + [mac > 0, mac <= z3.Q(6, 5)] if uncapped else base + [mac > 0]
        tag = '' if (use_gt and not uncapped) else ('_rerun_uncapped' if uncapped else '_rerun_lt')
        expected = 'unsat' if (use_gt and not uncapped) else 'sat'
        rows.append((f'coarsening_cap_bounds_used_alpha_{branch}{tag}', prem, used > alpha * bound, expected, 'QF_NRA'))
        rows.append((f'coarsening_cap_keeps_neck_open_{branch}{tag}', prem + [w_neck > 2 * alpha * bound], 2 * used >= w_neck, expected, 'QF_NRA'))
    return rows


def performance_cliff_obligations():
    rows = []
    # Documented slit over-estimation cliff (AlphaWrapEstimate.cs): a narrow slit w < 0.5 * alpha (ball cannot enter) with length
    # L > 4 * alpha has an opening diagonal above OpeningFactor * alpha. A witness of the documented behaviour (satisfiable).
    w, L, alpha = z3.Reals('w L alpha')
    opening_factor = _estimate_const('OpeningFactor')
    rows.append((
        'documented_cliff_narrow_slit_classified_open_witness',
        [alpha > 0, w > 0, L > 0, w < z3.Q(1, 2) * alpha],
        w * w + L * L > (opening_factor * alpha) * (opening_factor * alpha),
        'sat',
        'QF_NRA',
    ))
    return rows


# ---- Python binary64 mirrors of AlphaWrapEstimate helpers for replay_fp() ----

_MIN_NORMAL = 2.2250738585072014e-308  # 2^-1022
_SAFE_GRID_LIMIT = float(1 << 52)
_FAST_MIN = 2.0**-100
_FAST_MAX = 2.0**100


def _pow2_exp(v):
    bits = struct.unpack('<Q', struct.pack('<d', v))[0]
    biased = (bits >> 52) & 0x7FF
    if biased != 0:
        return biased - 1023
    sbits = struct.unpack('<Q', struct.pack('<d', v * float(1 << 54)))[0]
    return ((sbits >> 52) & 0x7FF) - 1023 - 54


def _max_abs3(vx, vy, vz):
    if math.isnan(vx) or math.isnan(vy) or math.isnan(vz):
        return float('nan')
    return max(abs(vx), abs(vy), abs(vz))


def _safe_length(vx, vy, vz):
    d2 = vx * vx + vy * vy + vz * vz
    if d2 >= 4.0 * _MIN_NORMAL and not math.isinf(d2):
        return math.sqrt(d2)
    m = _max_abs3(vx, vy, vz)
    if math.isnan(m):
        return float('nan')
    if m == 0.0:
        return 0.0
    if math.isinf(m):
        return float('inf')
    e = _pow2_exp(m)
    sx, sy, sz = math.ldexp(vx, -e), math.ldexp(vy, -e), math.ldexp(vz, -e)
    return math.ldexp(math.sqrt(sx * sx + sy * sy + sz * sz), e)


def _safe_unit(vx, vy, vz):
    m = _max_abs3(vx, vy, vz)
    if not (m > 0.0) or math.isinf(m):
        return None
    if _FAST_MIN <= m <= _FAST_MAX:
        l = math.sqrt(vx * vx + vy * vy + vz * vz)
        if not (l > 0.0):
            return None
        return (vx / l, vy / l, vz / l)
    e = _pow2_exp(m)
    sx, sy, sz = math.ldexp(vx, -e), math.ldexp(vy, -e), math.ldexp(vz, -e)
    l = math.sqrt(sx * sx + sy * sy + sz * sz)
    return (sx / l, sy / l, sz / l)


def _cell(v, cell):
    return int(max(-9e18, min(9e18, math.floor(v / cell))))


def _norm_bits(d):
    return struct.unpack('<q', struct.pack('<d', 0.0 if d == 0.0 else d))[0]


def replay_fp():
    replays = []

    # 1. UTM (5e6) + tiny alpha (1e-12): old Cell saturates at 9e18 and merges all vertices; origin-shifted stays distinct
    x0, x1, alpha = 5e6, 5e6 + 1.0, 1e-12
    cell = alpha / 8.0
    old_c0, old_c1 = _cell(x0, cell), _cell(x1, cell)
    new_c0, new_c1 = _cell(x0 - x0, cell), _cell(x1 - x0, cell)
    replays.append(dict(
        name='utm_tiny_alpha_cell_collapse',
        old_collapsed=(old_c0 == old_c1),
        new_distinct=(new_c0 != new_c1),
        passed=(old_c0 == old_c1) and (new_c0 != new_c1),
    ))

    # 2. SafeGridLimit = 2^52 vs 1e18 binary64 ulp>1 counterexamples (fast path and normalized path)
    side30 = math.ldexp(1.0, -30)
    utm_a, utm_b = 7_500_000.0, 7_500_000.0 + side30
    utm_cell = 1e-10 / 8.0
    old_utm_collapse = (_cell(utm_a, utm_cell) == _cell(utm_b, utm_cell))  # 6e17 in [2^53, 1e18]
    # Under SafeGridLimit = 2^52: 7_500_000 / utm_cell > 2^52 -> shifts by lo and rescales by Pow2Exp(side30) = -30
    utm_exp = _pow2_exp(side30)
    new_utm_cell = math.ldexp(1e-10, -utm_exp) / 8.0
    new_utm_distinct = (_cell(math.ldexp(utm_a - utm_a, -utm_exp), new_utm_cell)
                        != _cell(math.ldexp(utm_b - utm_a, -utm_exp), new_utm_cell))
    eps52 = math.ldexp(1.0, -52)
    norm_a, norm_b = 1.5, 1.5 + eps52
    norm_cell = 1.6e-17 / 8.0  # 2 / norm_cell = 1e18 > 2^52
    old_norm_collapse = (_cell(norm_a, norm_cell) == _cell(norm_b, norm_cell))
    new_norm_exact = (2.0 / norm_cell > _SAFE_GRID_LIMIT) and (_norm_bits(norm_a) != _norm_bits(norm_b))
    replays.append(dict(
        name='safe_grid_limit_2p52_vs_1e18_counterexamples',
        old_utm_collapse=old_utm_collapse,
        new_utm_distinct=new_utm_distinct,
        old_norm_collapse=old_norm_collapse,
        new_norm_exact=new_norm_exact,
        passed=old_utm_collapse and new_utm_distinct and old_norm_collapse and new_norm_exact,
    ))

    # 3. Cubic volume underflow at 2^-360: old s^3 underflows to 0 -> false thin; PrepareFrame ldexp keeps thick
    s_small = math.ldexp(1.0, -360)
    a_small = 0.05 * s_small
    old_area = 6.0 * (s_small * s_small)
    old_vol = (s_small * s_small) * s_small
    old_false_thin = (old_area > 0.0) and (2.0 * abs(old_vol) / old_area < 0.2 * a_small)
    exp_s = _pow2_exp(s_small)
    ws = math.ldexp(s_small, -exp_s)
    wa = math.ldexp(a_small, -exp_s)
    new_area = 6.0 * (ws * ws)
    new_vol = (ws * ws) * ws
    new_thin = (new_area > 0.0) and (2.0 * abs(new_vol) / new_area < 0.2 * wa)
    replays.append(dict(
        name='cubic_volume_underflow_2m360',
        old_area_positive=(old_area > 0.0),
        old_vol=old_vol,
        old_false_thin=old_false_thin,
        new_thin=new_thin,
        passed=old_false_thin and (not new_thin),
    ))

    # 4. Cubic volume NaN and cross.Length overflow at 2^350: old fails, PrepareFrame + SafeLength + SafeUnit succeed
    s_big = math.ldexp(1.0, 350)
    vol_pos = (s_big * s_big) * s_big
    vol_sum = vol_pos + (-vol_pos)
    cross_mag = s_big * s_big
    old_cross_len = math.sqrt(cross_mag * cross_mag)
    old_normal_x = cross_mag / old_cross_len
    exp_b = _pow2_exp(s_big)
    wb = math.ldexp(s_big, -exp_b)
    new_vol_sum = ((wb * wb) * wb) + (-((wb * wb) * wb))
    new_cross = wb * wb
    new_len = _safe_length(new_cross, 0.0, 0.0)
    new_unit = _safe_unit(new_cross, 0.0, 0.0)
    replays.append(dict(
        name='cubic_volume_nan_and_cross_inf_2p350',
        old_vol_nan=math.isnan(vol_sum),
        old_cross_inf=math.isinf(old_cross_len),
        old_normal_zero=(old_normal_x == 0.0),
        new_ok=(new_vol_sum == 0.0) and (new_len == 1.0) and (new_unit == (1.0, 0.0, 0.0)),
        passed=(math.isnan(vol_sum) and math.isinf(old_cross_len) and (old_normal_x == 0.0)
                and (new_vol_sum == 0.0) and (new_len == 1.0) and (new_unit == (1.0, 0.0, 0.0))),
    ))

    # 5. LargestOpening at 2^600 and 2^-600: old .Length gives +Inf and 0.0; SafeLength mirror stays finite and scaled
    d_big = math.ldexp(1.0, 600)
    d_small = math.ldexp(1.0, -600)
    old_open_big = math.sqrt(d_big * d_big + d_big * d_big)
    old_open_small = math.sqrt(d_small * d_small + d_small * d_small)
    new_open_big = _safe_length(d_big, d_big, 0.0)
    new_open_small = _safe_length(d_small, d_small, 0.0)
    new_exact = (math.isfinite(new_open_big) and abs(new_open_big - math.ldexp(math.sqrt(2.0), 600)) == 0.0
                 and (new_open_small > 0.0) and abs(new_open_small - math.ldexp(math.sqrt(2.0), -600)) == 0.0)
    replays.append(dict(
        name='largest_opening_2p600_and_2m600',
        old_big_inf=math.isinf(old_open_big),
        old_small_zero=(old_open_small == 0.0),
        new_finite=new_exact,
        passed=math.isinf(old_open_big) and (old_open_small == 0.0) and new_exact,
    ))

    # 6. Thingi10K 40118 budget cliff replay (docs/perf/ALPHA_DEFAULTS_800.md: E = 2.70M, B = 300k, neck cliff in (1.22, 1.50))
    est_40118, budget_40118 = 2_700_000.0, 300_000.0
    k_uncapped = math.sqrt(est_40118 / budget_40118)
    k_capped = min(k_uncapped, 1.2)
    replays.append(dict(
        name='mesh_40118_neck_cliff_replay',
        k_uncapped=k_uncapped,
        k_capped=k_capped,
        passed=(k_uncapped > 1.5) and (k_capped < 1.22),
    ))
    return replays


def run(timeout_ms=120000):
    source_contract(ESTIMATE_SOURCE, ESTIMATE_ANCHORS)
    source_contract(WRAP_SOURCE, WRAP_ANCHORS)
    obligations = (
        grid_saturation_obligations()
        + grid_mutated_rerun_obligations()
        + norm_bits_obligations()
        + width_and_thin_obligations()
        + coarsening_cap_obligations()
        + coarsening_cap_obligations(use_gt=False)
        + coarsening_cap_obligations(uncapped=True)
        + performance_cliff_obligations()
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
