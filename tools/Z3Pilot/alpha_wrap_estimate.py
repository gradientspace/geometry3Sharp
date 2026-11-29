"""Local Z3 obligations, lemmas, and binary64 replays for AlphaWrapEstimate.

Context: the documented Alpha Wrap budget and size-estimator cliffs (issues #1113, #1593, #1726, and Thingi10K 40118 in
docs/perf/ALPHA_DEFAULTS_800.md) and the extreme-scale range work on mesh_ops/AlphaWrapEstimate.cs.

Code obligations (constants read from the pinned C#; a rerun on a one-change copy of the source goes sat):
1. Grid welding: with fl(maxAbs / cell) <= SafeGridLimit (fast path) or fl(2 / workCell) <= SafeGridLimit (normalized path,
   coordinates in [0, 2]) the Cell quotient is below 2^53 and the 9e18 clamp, relative division error 2^-53. Reruns on one-change copies of the source: limit 1e18, the upper clamp 9e3, the lower clamp -9e3.
   Not modelled: WeldCells (cell = workAlpha / WeldCells is taken as the cell value) and the early checks of PrepareFrame.
2. NormBits: equal coordinates (-0 and +0 included) get one key. The model follows the C# text; the expectation is fixed, so
   dropping the zero normalization fails the row. Rerun without it: sat.
3. ThinFactor / OpeningFactor: a cube of side 0.61 alpha is not thin, a slab of thickness 0.2 alpha is thin, a slit longer than 4 alpha
   has an opening diagonal above OpeningFactor alpha. Reruns with ThinFactor 0.9 / 0.1 and OpeningFactor 5: sat.

Lemmas (premise-only or constant-free; they do not follow the code):
4. The thin and open decisions are invariant when lengths, areas and volumes are scaled by s, s^2, s^3 and alpha by s; controls drop
   the scaling of alpha. The branch conditions of IsOpenWidth / IsThinThickness (width > 0, limit > 0, absVolume == 0, rawLimit > 0)
   are not modelled.
5. The limited branch of the coarsening block of MeshAlphaWrap.cs never uses more than alpha * cap, for every value of coarse (the
   plain and the rim formula of coarse are not modelled). The comparison direction is read from the C#; a rerun with `<` is sat.

Replays: binary64 Python mirrors (not runs of the C#) of PrepareFrame, SafeLength, SafeUnit (fast and rescaled branch) and Cell:
UTM + 1e-12, 2^52 vs 1e18 counterexamples, 2^-360 cubic volume underflow, 2^350 cubic volume NaN and cross.Length overflow,
2^+-600 LargestOpening, the 40118 budget cliff. The C# behaviour is tested in AlphaWrapOffsetBandEstimateTests.

Everything pinned by an anchor and not named above (Analyze, the call sites in Terms / LargestOpening, the branches of IsOpenWidth /
IsThinThickness, the formulas of coarse, the span and early returns of PrepareFrame) is pinned for drift detection only.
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

# (pinned for drift detection only; the digest follows the offset scaling of #1726, which moved `offset *= coarsening` into the
# two branches with a single rounding of offset * coarse / alpha. The modelled `coarse / alpha > cap` and `alpha *= cap` are unchanged.)
WRAP_ANCHORS = [
    ('if (MaxEstimatedTriangles > 0 && EstimatedTriangles > MaxEstimatedTriangles) {', 'UsedAlpha = alpha; UsedOffset = offset;', 'efd14087148fc6212c1b00d6ec25dbd7d98a9cd2075c5b4351cae9e02e00a547'),
]


def _text(path, mutation=None):
    """The pinned source; mutation = (old, new) is a one-change copy of it for the mutated reruns."""
    text = (ROOT / path).read_text(encoding='utf-8-sig')
    if mutation is not None:
        if mutation[0] not in text:
            raise ValueError(f'{path}: mutation target not found: {mutation[0]}')
        text = text.replace(mutation[0], mutation[1], 1)
    return text


def _const(path, pattern, mutation=None):
    """The value of a C# numeric constant read from the pinned source (an obligation follows the code, not a copy of it)."""
    text = _text(path, mutation)
    match = re.search(pattern, text)
    if match is None:
        raise ValueError(f'{path}: constant not found: {pattern}')
    return Fraction(float(match.group(1)))


def _estimate_const(name, mutation=None):
    return _const(ESTIMATE_SOURCE, r'(?:const double|static readonly double) ' + name + r' = ([0-9.e+-]+);', mutation)


def _cell_clamp(mutation=None):
    """The clamp of Cell: both literals of Math.Max(-lower, Math.Min(upper, ...)); the smaller magnitude bounds the result."""
    text = _text(ESTIMATE_SOURCE, mutation)
    match = re.search(r'static long Cell\(double v, double cell\) => \(long\)Math\.Max\(-([0-9.e+]+), Math\.Min\(([0-9.e+]+), ', text)
    if match is None:
        raise ValueError('Cell clamp not found')
    return min(Fraction(float(match.group(1))), Fraction(float(match.group(2))))


def grid_saturation_obligations(mutation=None):
    """Cell(v, cell) = floor(v / cell) stays an exact binary64 integer below 2^53 (and under the +-9e18 clamp) on both paths
    that PrepareFrame admits: the fast path (maxAbs / cell <= SafeGridLimit) and the normalized path (coordinates in [0, 2) and
    not exactKeys, i.e. 2 / workCell <= SafeGridLimit). Division and the comparison are modelled with relative error 2^-53.
    SafeGridLimit and the clamp are read from the source; mutation = (old, new) reruns on a one-change copy of it (expected sat)."""
    rows = []
    limit = _estimate_const('SafeGridLimit', mutation)
    clamp = _cell_clamp(mutation)
    expected = 'unsat' if mutation is None else 'sat'
    tag = '' if mutation is None else '_rerun'
    u = Fraction(1, 1 << 53)
    c, v, m, d1, d2 = z3.Reals('cell v maxAbs d_cmp d_quot')
    err = [d1 >= -u, d1 <= u, d2 >= -u, d2 <= u]
    two53 = 1 << 53
    # normalized path: coordinate v in [0, 2], not exactKeys: fl(2 / cell) <= limit; cell = workAlpha / WeldCells
    normalized = [c > 0, v >= 0, v <= 2] + err + [(2 / c) * (1 + d1) <= limit]
    quotient = (v / c) * (1 + d2)
    if mutation is None:
        rows.append(('grid_normalized_path_reachable', normalized, quotient > 1, 'sat', 'QF_NRA'))
    rows.append(('grid_normalized_path_quotient_below_2p53_and_clamp' + tag, normalized,
                 z3.Or(quotient >= two53, quotient >= clamp), expected, 'QF_NRA'))
    # fast path: |v| <= maxAbs and fl(maxAbs / cell) <= limit
    fast = [c > 0, v >= 0, m >= v, m > 0] + err + [(m / c) * (1 + d1) <= limit]
    if mutation is None:
        rows.append(('grid_fast_path_reachable', fast, quotient > 1, 'sat', 'QF_NRA'))
    rows.append(('grid_fast_path_quotient_below_2p53_and_clamp' + tag, fast,
                 z3.Or(quotient >= two53, quotient >= clamp), expected, 'QF_NRA'))
    return rows


GRID_MUTATIONS = [
    ('const double SafeGridLimit = 4503599627370496.0;', 'const double SafeGridLimit = 1000000000000000000.0;'),  # the old limit 1e18
    ('Math.Min(9e18,', 'Math.Min(9e3,'),                                                                          # the upper clamp
    ('Math.Max(-9e18,', 'Math.Max(-9e3,'),                                                                       # the lower clamp
]


def grid_mutated_rerun_obligations():
    out = []
    for i, mutation in enumerate(GRID_MUTATIONS):
        out += [(name + f'_{i}', prem, goal, expected, logic) for name, prem, goal, expected, logic in grid_saturation_obligations(mutation)]
    return out


def norm_bits_obligations(mutation=None):
    """NormBits (the exact-bit weld key): equal coordinates, -0 and +0 included, get one key. The model follows the C# text (parsed:
    `DoubleToInt64Bits(d == 0.0 ? 0.0 : d)` normalizes zero, `DoubleToInt64Bits(d)` does not, anything else fails); the expectation
    is fixed, so dropping the normalization from the code fails the row. mutation reruns on a one-change copy (expected sat)."""
    text = _text(ESTIMATE_SOURCE, mutation)
    if 'BitConverter.DoubleToInt64Bits(d == 0.0 ? 0.0 : d)' in text:
        normalize_zero = True
    elif 'static long NormBits(double d) => BitConverter.DoubleToInt64Bits(d);' in text:
        normalize_zero = False
    else:
        raise ValueError('NormBits: unknown form')
    x, y = z3.FPs('x y', z3.Float64())
    raw = lambda d: z3.fpToIEEEBV(d)
    bits = lambda d: z3.If(z3.fpIsZero(d), z3.BitVecVal(0, 64), raw(d)) if normalize_zero else raw(d)
    goal = z3.And(z3.Not(z3.fpIsNaN(x)), z3.Not(z3.fpIsNaN(y)), z3.fpEQ(x, y), bits(x) != bits(y))
    name = 'norm_bits_equal_coordinates_share_a_key' + ('' if mutation is None else '_rerun')
    return [(name, [], goal, 'unsat' if mutation is None else 'sat', None)]


def thin_constant_obligations(mutation=None):
    """Obligations that depend on the pinned ThinFactor and OpeningFactor (a rerun with one changed constant goes sat):
    a cube of side 0.61 alpha is not thin (2 V / A = L / 3 >= ThinFactor alpha needs ThinFactor <= 0.203), a slab of thickness
    0.2 alpha is thin (2 V / A < h <= ThinFactor alpha needs ThinFactor >= 0.2), and a slit longer than OpeningFactor alpha has an
    opening diagonal above OpeningFactor alpha (the documented over-estimate; needs OpeningFactor <= 4)."""
    thin = _estimate_const('ThinFactor', mutation if mutation and 'ThinFactor' in mutation[0] else None)
    opening_factor = _estimate_const('OpeningFactor', mutation if mutation and 'OpeningFactor' in mutation[0] else None)
    L, alpha, F, P, h, w, slit = z3.Reals('L alpha F P h w slit')
    stays = mutation is None
    rows = []
    rows.append(('cube_of_0p61_alpha_is_not_thin', [L > 0, alpha > 0, L == z3.Q(61, 100) * alpha],
                 2 * (L * L * L) < thin * alpha * (6 * L * L), 'unsat' if stays else 'sat', 'QF_NRA'))
    rows.append(('slab_of_0p2_alpha_is_thin', [F > 0, P > 0, alpha > 0, h == z3.Q(1, 5) * alpha],
                 2 * (F * h) >= thin * alpha * (2 * F + P * h), 'unsat' if stays else 'sat', 'QF_NRA'))
    rows.append(('slit_longer_than_4_alpha_has_opening_diagonal_above_opening_factor_alpha',
                 [alpha > 0, w > 0, slit > 4 * alpha, w < z3.Q(1, 2) * alpha],
                 w * w + slit * slit <= (opening_factor * alpha) * (opening_factor * alpha), 'unsat' if stays else 'sat', 'QF_NRA'))
    return rows


def thin_constant_rerun_obligations():
    out = []
    for tag, mutation in (('thin_factor_0p1', ('static readonly double ThinFactor = 0.2;', 'static readonly double ThinFactor = 0.1;')),
                          ('thin_factor_0p9', ('static readonly double ThinFactor = 0.2;', 'static readonly double ThinFactor = 0.9;')),
                          ('opening_factor_5', ('public const double OpeningFactor = 4.0;', 'public const double OpeningFactor = 5.0;'))):
        for name, prem, goal, expected, logic in thin_constant_obligations(mutation):
            # (a rerun keeps the rows whose claim the changed constant breaks: a larger ThinFactor breaks the cube, a smaller one the slab)
            relevant = (tag == 'thin_factor_0p9' and 'cube' in name) or (tag == 'thin_factor_0p1' and 'slab' in name) or (tag == 'opening_factor_5' and 'slit' in name)
            if relevant:
                out.append((name + '_rerun_' + tag, prem, goal, expected, logic))
    return out


def scale_lemmas():
    """Lemmas, not code obligations: they are constant-free (ThinFactor and OpeningFactor cancel), so they do not follow the pinned
    code. They state why the normalized frame may decide thin / open in its own units: with lengths, areas and volumes scaled by s,
    s^2, s^3 and workAlpha = alpha / s the thin and open decisions are those of the input units. The branch conditions of IsOpenWidth
    and IsThinThickness (width > 0, limit > 0, absVolume == 0, rawLimit > 0) are NOT modelled; those spans are pinned for drift only.
    Each lemma has a control that drops the scaling of alpha."""
    t, o = z3.Reals('thin_factor_symbol opening_factor_symbol')
    s, vw, aw, aln, ow = z3.Reals('s volume_work area_work alpha_work opening_work')
    base = [s > 0, vw >= 0, aw > 0, aln > 0, t > 0, o > 0]
    in_thin = 2 * (s * s * s * vw) / (s * s * aw) < t * (s * aln)
    in_open = s * ow > o * (s * aln)
    return [
        ('lemma_thin_decision_is_scale_invariant', base, z3.Xor(2 * vw / aw < t * aln, in_thin), 'unsat', 'QF_NRA'),
        ('lemma_thin_decision_needs_alpha_scaled_control', base, z3.Xor(2 * vw / aw < t * aln, 2 * (s * s * s * vw) / (s * s * aw) < t * aln), 'sat', 'QF_NRA'),
        ('lemma_open_decision_is_scale_invariant', base + [ow >= 0], z3.Xor(ow > o * aln, in_open), 'unsat', 'QF_NRA'),
        ('lemma_open_decision_needs_alpha_scaled_control', base + [ow >= 0], z3.Xor(ow > o * aln, s * ow > o * aln), 'sat', 'QF_NRA'),
    ]


def coarsening_cap_obligations(mutation=None):
    """The limited branch of the coarsening block of MeshAlphaWrap.cs: `coarse / alpha > cap ? alpha * cap : coarse` never exceeds
    alpha * cap. This holds for every value of coarse (the plain and the rim formula of coarse are NOT modelled; they are pinned for
    drift only), so it is a lemma about the comparison; the comparison direction is read from the pinned C#, the expectation is fixed
    and a rerun on a source with `<` is sat."""
    text = _text(WRAP_SOURCE, mutation)
    match = re.search(r'if \(coarse / alpha (>=|<=|>|<) cap\)', text)
    if match is None:
        raise ValueError('coarsening comparison not found')
    op = match.group(1)
    alpha, coarse, cap, w_neck = z3.Reals('alpha coarse cap w_neck')
    prem = [alpha > 0, coarse > 0, cap >= 1]
    ratio = coarse / alpha
    exceeds = {'>': ratio > cap, '>=': ratio >= cap, '<': ratio < cap, '<=': ratio <= cap}[op]
    used = z3.If(exceeds, alpha * cap, coarse)
    tag = '' if mutation is None else '_rerun_lt'
    expected = 'unsat' if mutation is None else 'sat'
    return [(f'lemma_coarsening_limited_alpha_never_exceeds_alpha_times_cap{tag}', prem, used > alpha * cap, expected, 'QF_NRA'),
            (f'lemma_coarsening_neck_wider_than_2_alpha_cap_stays_open{tag}', prem + [w_neck > 2 * alpha * cap], 2 * used >= w_neck, expected, 'QF_NRA')]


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
        + norm_bits_obligations(('BitConverter.DoubleToInt64Bits(d == 0.0 ? 0.0 : d)', 'BitConverter.DoubleToInt64Bits(d)'))
        + thin_constant_obligations()
        + thin_constant_rerun_obligations()
        + scale_lemmas()
        + coarsening_cap_obligations()
        + coarsening_cap_obligations(('if (coarse / alpha > cap)', 'if (coarse / alpha < cap)'))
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
