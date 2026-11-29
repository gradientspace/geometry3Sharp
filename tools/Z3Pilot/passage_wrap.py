"""Local PassageWrap obligations and binary64 boundary replays.

What is shown, by kind:

* Obligations tied to the C# text (`mesh_ops/PassageWrap.cs`, read by `max_alpha_obligations` and `interval_rounding_obligations`): the scaled
  form `MaxAlphaScaled` is the root of the clearance equation, the closed form of `MaxAlpha` (the bits of the original code on the ordinary range
  away from the blocked limit) and the scaled form are one function in real arithmetic, and `IntervalLowerBound` never exceeds the exact
  (fa + fb - len) / 2 (outward rounding, evaluated in a 3-bit exponent, 3-bit significand format, since Z3 does not decide binary64
  multiplication; rounding is monotone, so the argument does not depend on the format). Each has a `_control_` rerun on a one-change copy of the
  C# text (a wrong factor in disc, a sign in the closed form, the outward rounding removed) that must be sat. Removing a single outward-rounding
  layer is not observable: halfSum, halfLen and the result are each rounded outward, which is a redundancy of the code.
* `lemma_*` and `design_doc_*`: facts of real arithmetic from their premises alone (optimality, monotonicity in the pin radius, the barycentric
  identity and Claims 1-2 and the 1-Lipschitz bound of docs/design/PASSAGE_WRAP.md). They hold whatever the C# text says; they have no controls.
* Replays (binary64, Z3 floating point on concrete values, or exact fractions): the constants of the C# text are 2^-100, 2^100, 2^-20 and 2^-10 (the
  ordinary range and the thresholds of #1777), the dispatch of MaxAlpha at r = 3, p = 3 - 2^-50 and at k = 1 - 2^-50 picks the scaled form, and the closed form
  over-estimates at r = 7, p = r - ulp(r), ratio 3 by more than 5 %, the two forms agree to 1e-8 at the threshold, and the extreme-scale witnesses (2^600, 2^-600,
  `IntervalLowerBound` overflow, `SafeLength` subnormal squares, `PolylineDistance` dot underflow, `estimate` division order, adjacent-double
  stall). All `MaxAlpha` replays (the 2^+-600 witnesses, the dispatch, the closed form and the scaled form) evaluate a Python transcription of the C# expressions, not the C# text; the `lemma_` row of the error bound is arithmetic on the formula of the C# comment, not a derivation.
* Pinned but not modelled, for drift detection only: the closed-form dispatch condition itself (checked by the replay values, not parsed),
  `SafeLength`, the rest of `PolylineClearance` (the margin 1e-12 * diag, the branch and bound loop), `estimate` and `SegmentDistance` beyond the
  dot-underflow replay. A changed span fails `source_contract` until it is reviewed and its hash updated.
"""
from fractions import Fraction
import math
import re

import z3

from check_pilot_obligations import ROOT, check_expr, main, report, source_contract

SOURCE = 'mesh_ops/PassageWrap.cs'
ANCHORS = [
    ('const double MinNormal', 'public PassageWrap(DMesh3 mesh)',
     '8021655adbab34c0dcf7512a5a0c06d63099fbd26292ce59956f64724436ab06'),
    ('public static double MaxAlpha(', 'static double SafeLength(',
     '03283ee829794d3d843beaebd3d51f36758c2e94c4bb3e2ace0f3416c1611658'),
    ('static double SafeLength(', 'internal static void PolylineClearance(',
     '4590fbddece271709362b724e4f8754d39f50c09eba5450de319435dddc99f50'),
    ('internal static void PolylineClearance(', 'public bool Compute()',
     'c8c7e9255bd91fecb76718a353537dbd3bc83fbe3a5e39f0e291f64e062d4a1d'),
    ('double estimate(double alpha, bool openToo)', 'sealed class MinHeap',
     'c371f55870e4d480c6f461476193ae75c8ed8d3c576ef3e93a0018249f625eee'),
    ('static double PolylineDistance(', 'PassagePinResult[] measure(',
     '903566d5b938016c50471ba9a849f09292e58c75921af64375384fc343b1a14f'),
]


def barycentric_and_clearance_obligations(timeout_ms):
    # 1. Per-axis barycentric variance identity (*): summing over x, y, z gives
    #    sum l_i |p_i - m|^2 = |q - m|^2 + sum l_i |p_i - q|^2 for any m.
    p1, p2, p3, m, l1, l2 = z3.Reals('p1 p2 p3 m l1 l2')
    l3 = 1 - l1 - l2
    q = l1 * p1 + l2 * p2 + l3 * p3
    lhs = l1 * (p1 - m) ** 2 + l2 * (p2 - m) ** 2 + l3 * (p3 - m) ** 2
    rhs = (q - m) ** 2 + l1 * (p1 - q) ** 2 + l2 * (p2 - q) ** 2 + l3 * (p3 - q) ** 2
    bary_premises = [l1 >= 0, l2 >= 0, l3 >= 0]

    # 2. Claims 1 & 2 from (*).
    r, d, a, R, d_qm2, s_pq, s_py, d_yq2 = z3.Reals('r d a R d_qm2 s_pq s_py d_yq2')
    claim1_premises = [
        r > 0, d >= 0, a > 0, R >= 0, d_qm2 >= 0,
        r - d > a,
        s_pq >= (r - d) * (r - d),
        R * R == d_qm2 + s_pq,
    ]
    claim2_premises = [
        r > 0, d >= 0, a > 0, R >= 0,
        r - d >= 0,
        R <= a,
        s_pq >= (r - d) * (r - d),
        s_py <= R * R,
        d_yq2 == s_pq - s_py,
    ]

    return [
        check_expr('design_doc_barycentric_identity_premises_reachable', bary_premises,
                   z3.And(l1 > 0, l2 > 0, l3 > 0, p1 != p2), 'sat', timeout_ms, 'QF_NRA'),
        check_expr('design_doc_lemma_barycentric_variance_identity_can_fail', bary_premises,
                   lhs != rhs, 'unsat', timeout_ms, 'QF_NRA'),
        check_expr('design_doc_claim1_premises_reachable', claim1_premises,
                   R > a, 'sat', timeout_ms, 'QF_NRA'),
        check_expr('design_doc_lemma_claim1_interface_facet_can_contain_axis_point', claim1_premises,
                   R <= a, 'unsat', timeout_ms, 'QF_NRA'),
        check_expr('design_doc_claim2_premises_reachable', claim2_premises,
                   d_yq2 >= (r - d) * (r - d) - a * a, 'sat', timeout_ms, 'QF_NRA'),
        check_expr('design_doc_lemma_claim2_clearance_can_violate_lower_bound', claim2_premises,
                   d_yq2 < (r - d) * (r - d) - a * a, 'unsat', timeout_ms, 'QF_NRA'),
        check_expr('design_doc_lemma_claim2_without_empty_ball_cap_can_violate_bound',
                   [r > 0, d >= 0, a > 0, R > a, r - d >= 0, s_pq >= (r - d) * (r - d),
                    s_py <= R * R, d_yq2 == s_pq - s_py],
                   d_yq2 < (r - d) * (r - d) - a * a, 'sat', timeout_ms, 'QF_NRA'),
    ]


class _SqrtModel:
    """Math.Sqrt of the C# text as a fresh real s >= 0 with s * s == x."""

    def __init__(self, constraints):
        self.constraints = constraints
        self.count = 0

    def Sqrt(self, x):
        self.count += 1
        root = z3.Real(f'sqrt{self.count}')
        self.constraints += [root >= 0, root * root == x]
        return root


def _statements(text, start, end='\n        }\n'):
    """The statements of the C# method body that follows `start` (a brace-delimited block)."""
    left = text.index('{', text.index(start))
    body = text[left + 1:text.index(end, left)]
    return [line.strip() for line in body.split('\n') if line.strip() and not line.strip().startswith('//')]


def _run_statements(lines, env, constraints):
    """Evaluates `double name = expr;` and `return expr;` lines of the C# text over z3 reals."""
    env = dict(env, Math=_SqrtModel(constraints))
    result = None
    for line in lines:
        line = line.rstrip(';')
        if line.startswith('double '):
            name, expr = line[len('double '):].split('=', 1)
            env[name.strip()] = eval(expr, {}, env)
        elif line.startswith('return '):
            result = eval(line[len('return '):], {}, env)
    return result


def scaled_form_from_source(text, r, p, k):
    """The real-arithmetic value of MaxAlphaScaled as written in the C# text: (value, side constraints)."""
    constraints = []
    value = _run_statements(_statements(text, 'internal static double MaxAlphaScaled('), dict(r=r, p=p, k=k), constraints)
    return value, constraints


def closed_form_from_source(text, r, p, k):
    """The real-arithmetic value of the closed form line of MaxAlpha (the bits of the original code on the ordinary range)."""
    line = next(l.strip() for l in text.split('\n') if 'Math.Sqrt(r * r * k * k' in l)
    constraints = []
    value = _run_statements([line], dict(r=r, p=p, k=k), constraints)
    return value, constraints


def source_constants(text):
    """OrdinaryMin, OrdinaryMax, NearBlockedFraction and NearOneMinusKSquared from the C# text."""
    m = re.search(r'const double OrdinaryMin = ([^,]+), OrdinaryMax = ([^;]+);', text)
    f = re.search(r'const double NearBlockedFraction = ([^;]+);', text)
    n = re.search(r'const double NearOneMinusKSquared = ([^;]+);', text)
    return float(m.group(1)), float(m.group(2)), float(f.group(1)), float(n.group(1))


def max_alpha_obligations(timeout_ms, text=None):
    text = text if text is not None else (ROOT / SOURCE).read_text(encoding='utf-8-sig')
    r, p, k = z3.Reals('r p k')
    domain = [r > 0, p >= 0, p < r, k > 0, k < 1]

    def source_rows(source, suffix='', which=('root', 'equal')):
        a, side_a = scaled_form_from_source(source, r, p, k)
        c, side_c = closed_form_from_source(source, r, p, k)
        premises = domain + side_a + side_c
        rows = []
        if 'root' in which:
            # the root of the defining equation (r - k a)^2 - a^2 = p^2 with r - k a > 0 (the carved wrap keeps the pin)
            rows.append(check_expr('max_alpha_scaled_form_is_the_root_of_the_clearance_equation' + suffix, domain + side_a,   # (the closed form's square root is not involved)
                                   z3.Or(a <= 0, r - k * a <= 0, (r - k * a) ** 2 - a * a != p * p),
                                   'unsat' if not suffix else 'sat', timeout_ms, 'QF_NRA'))
        if 'equal' in which:
            # anchors 1 and 2: the closed form (ordinary range) and the scaled form (outside it, near the blocked limit) are one function in real arithmetic
            rows.append(check_expr('max_alpha_closed_form_equals_scaled_form_in_real_arithmetic' + suffix, premises,
                                   c != a, 'unsat' if not suffix else 'sat', timeout_ms, 'QF_NRA'))
        return rows

    rows = [check_expr('max_alpha_premises_reachable', domain, z3.And(r > 0, k < 1), 'sat', timeout_ms, 'QF_NRA')]
    rows += source_rows(text)
    # mutated reruns on one-change copies of the C# text: a wrong factor in disc, a sign in the closed form
    for before, after, label, which in (
        ('(1.0 - k) * (1.0 + k) * diffSq', '(1.0 - k) * (1.0 - k) * diffSq', '_control_disc_factor', ('root', 'equal')),
        ('(-r * k + Math.Sqrt(', '(r * k + Math.Sqrt(', '_control_closed_form_sign', ('equal',)),
    ):
        mutated = text.replace(before, after, 1)
        if mutated == text:
            raise ValueError(f'control mutation not found: {before}')
        rows += source_rows(mutated, label, which)

    # lemmas about the clearance equation, from their premises alone (the root a satisfies a * (k + s) == r * diff_sq, s^2 == disc)
    u, a, a2, s = z3.Reals('u a a2 s')
    diff_sq = (1 - u) * (1 + u)
    disc = k * k + (1 - k) * (1 + k) * diff_sq
    rr = z3.Real('rr')
    pp = rr * u
    root_premises = [rr > 0, u >= 0, u < 1, k > 0, k < 1, s > 0, s * s == disc, a * (k + s) == rr * diff_sq]
    larger_premises = root_premises + [a2 > a, rr - k * a2 >= 0]
    smaller_premises = root_premises + [a2 > 0, a2 < a, rr - k * a2 >= 0]
    blocked_premises = [rr > 0, u >= 1, k > 0, k < 1, a > 0, rr - k * a >= 0]
    u2, s2, h1, h2 = z3.Reals('u2 s2 h1 h2')
    diff_sq2 = (1 - u2) * (1 + u2)
    mono_u_premises = [
        u >= 0, u < u2, u2 < 1, k > 0, k < 1,
        s > 0, s * s == disc,
        s2 > 0, s2 * s2 == k * k + (1 - k) * (1 + k) * diff_sq2,
        h1 * (k + s) == diff_sq,
        h2 * (k + s2) == diff_sq2,
    ]
    rows += [
        check_expr('lemma_larger_alpha_premises_reachable', larger_premises, a2 > a, 'sat', timeout_ms, 'QF_NRA'),
        check_expr('lemma_larger_alpha_cannot_satisfy_clearance_bound', larger_premises,
                   a2 * a2 + pp * pp <= (rr - k * a2) ** 2, 'unsat', timeout_ms, 'QF_NRA'),
        check_expr('lemma_smaller_alpha_satisfies_clearance_bound', smaller_premises,
                   a2 * a2 + pp * pp < (rr - k * a2) ** 2, 'sat', timeout_ms, 'QF_NRA'),
        check_expr('lemma_blocked_pin_premises_reachable', blocked_premises, a > 0, 'sat', timeout_ms, 'QF_NRA'),
        check_expr('lemma_blocked_pin_has_no_positive_valid_alpha', blocked_premises,
                   a * a + pp * pp <= (rr - k * a) ** 2, 'unsat', timeout_ms, 'QF_NRA'),
        check_expr('lemma_mono_u_premises_reachable', mono_u_premises, h2 < h1, 'sat', timeout_ms, 'QF_NRA'),
        check_expr('lemma_max_alpha_strictly_decreasing_in_pin_radius', mono_u_premises,
                   h2 >= h1, 'unsat', timeout_ms, 'QF_NRA'),
    ]
    return rows


SMALL_EBITS, SMALL_SBITS = 3, 3
SMALL = z3.FPSort(SMALL_EBITS, SMALL_SBITS)
STEP_SCALE = 2.0 ** (SMALL_SBITS - 1 - (2 - 2 ** (SMALL_EBITS - 1)))   # 1 / the subnormal step of SMALL: 16
MID = z3.FPSort(SMALL_EBITS + 3, SMALL_SBITS)   # SMALL's significand with room to scale by STEP_SCALE exactly
FIXED_BITS = 16   # every finite SMALL value is an integer multiple of the subnormal step, below 2^4 in magnitude: at most 2^8 steps


def _next_up(x):
    """The next float above x in SMALL (ExactInterval.Up moves at least that far, see math/ExactIntervals.cs)."""
    bits = z3.fpToIEEEBV(x)
    one = z3.BitVecVal(1, bits.size())
    min_sub = z3.fpBVToFP(one, SMALL)
    return z3.If(z3.fpIsZero(x), min_sub,
                 z3.If(z3.fpIsNegative(x), z3.fpBVToFP(bits - one, SMALL), z3.fpBVToFP(bits + one, SMALL)))


class _ExactIntervalModel:
    @staticmethod
    def Up(x):
        return _next_up(x)

    @staticmethod
    def Down(x):
        return z3.fpNeg(_next_up(z3.fpNeg(x)))


def interval_rounding_obligations(timeout_ms, text=None):
    """Outward rounding of IntervalLowerBound, evaluated from the C# text in a 3-bit exponent, 3-bit significand format.

    Rounding is monotone and nextUp/nextDown move past the rounded value, so the argument does not depend on the format; Z3 does not
    decide binary64 add/multiply. The real ExactInterval.Up(x) is at least the next float above x (x + |x| * (2^-53 + 2^-105), rounded)."""
    text = text if text is not None else (ROOT / SOURCE).read_text(encoding='utf-8-sig')
    fa, fb, length = z3.FPs('fa fb len', SMALL)
    finite_nonneg = [z3.Not(z3.fpIsNaN(v)) for v in (fa, fb, length)] + [z3.Not(z3.fpIsInf(v)) for v in (fa, fb, length)] \
        + [z3.fpGEQ(v, z3.FPVal(0.0, SMALL)) for v in (fa, fb, length)]

    def rows_for(source, suffix=''):
        lines = _statements(source, 'static double IntervalLowerBound(', end='\n        }\n')
        env = dict(fa=fa, fb=fb, len=length, ExactInterval=_ExactIntervalModel)
        result = None
        for line in lines:
            line = line.rstrip(';')
            if line.startswith('double '):
                name, expr = line[len('double '):].split('=', 1)
                env[name.strip()] = eval(expr, {}, env)
            elif line.startswith('return '):
                result = eval(line[len('return '):], {}, env)
        premises = finite_nonneg + [z3.Not(z3.fpIsNaN(result)), z3.Not(z3.fpIsInf(result))]
        rne = z3.RNE()
        # every finite SMALL value is an integer number of subnormal steps 2^-4, so (fa + fb - len) and 2 * result are exact in a bit vector:
        # the result exceeds the half difference iff 2 * result > fa + fb - len (in steps)
        steps = lambda v: z3.fpToSBV(z3.RTZ(), z3.fpMul(rne, z3.fpFPToFP(rne, v, MID), z3.FPVal(STEP_SCALE, MID)), z3.BitVecSort(FIXED_BITS))
        exact2 = steps(fa) + steps(fb) - steps(length)
        twice = 2 * steps(result)
        return [check_expr('interval_lower_bound_never_exceeds_the_exact_half_difference' + suffix, premises,
                           twice > exact2, 'unsat' if not suffix else 'sat', timeout_ms, 'QF_BVFP')]

    rows = rows_for(text)
    # control: the outward rounding removed (every ExactInterval.Up/Down call replaced by plain parentheses); removing one layer alone is
    # not observable (halfSum, halfLen and the result are each rounded outward, a redundancy of the code)
    mutated = re.sub(r'ExactInterval\.(Up|Down)\(', '(', text)
    if mutated == text:
        raise ValueError('control mutation not found: ExactInterval calls')
    rows += rows_for(mutated, '_control_no_outward_rounding')
    return rows


def lipschitz_interval_obligations(timeout_ms):
    fa, fb, ft, L, t = z3.Reals('fa fb ft L t')
    lip_premises = [
        L >= 0, 0 <= t, t <= L,
        fa >= 0, fb >= 0, ft >= 0,
        fa - ft <= t, ft - fa <= t,
        fb - ft <= L - t, ft - fb <= L - t,
    ]
    return [
        check_expr('design_doc_lipschitz_interval_premises_reachable', lip_premises,
                   2 * ft >= fa + fb - L, 'sat', timeout_ms, 'QF_LRA'),
        check_expr('design_doc_lemma_lipschitz_interval_lower_bound_can_exceed_true_value', lip_premises,
                   2 * ft < fa + fb - L, 'unsat', timeout_ms, 'QF_LRA'),
        check_expr('design_doc_lemma_two_lipschitz_function_can_violate_one_lipschitz_lower_bound',
                   [L > 0, 0 <= t, t <= L, fa >= 0, fb >= 0, ft >= 0,
                    fa - ft <= 2 * t, fb - ft <= 2 * (L - t)],
                   2 * ft < fa + fb - L, 'sat', timeout_ms, 'QF_LRA'),
    ]


def _fp_max_alpha(f64, rnd, r_val, p_val, ratio_val):
    fp = lambda x: z3.FPVal(x, f64)
    r, p, ratio = fp(r_val), fp(p_val), fp(ratio_val)
    k = z3.fpDiv(rnd, fp(1.0), ratio)
    u = z3.fpDiv(rnd, p, r)
    one_minus_u = z3.fpDiv(rnd, z3.fpSub(rnd, r, p), r)
    one_plus_u = z3.fpAdd(rnd, fp(1.0), u)
    diff_sq = z3.fpMul(rnd, one_minus_u, one_plus_u)
    disc = z3.fpAdd(
        rnd,
        z3.fpMul(rnd, k, k),
        z3.fpMul(rnd, z3.fpMul(rnd, z3.fpSub(rnd, fp(1.0), k), z3.fpAdd(rnd, fp(1.0), k)), diff_sq),
    )
    return z3.fpMul(rnd, r, z3.fpDiv(rnd, diff_sq, z3.fpAdd(rnd, k, z3.fpSqrt(rnd, disc))))


def _fp_closed_form(f64, rnd, r_val, p_val, ratio_val):
    fp = lambda x: z3.FPVal(x, f64)
    r, p = fp(r_val), fp(p_val)
    k = z3.fpDiv(rnd, fp(1.0), fp(ratio_val))
    kk = z3.fpMul(rnd, k, k)
    one_minus_kk = z3.fpSub(rnd, fp(1.0), kk)
    rr = z3.fpMul(rnd, r, r)
    pp = z3.fpMul(rnd, p, p)
    s = z3.fpSqrt(rnd, z3.fpAdd(rnd, z3.fpMul(rnd, rr, kk), z3.fpMul(rnd, one_minus_kk, z3.fpSub(rnd, rr, pp))))
    return z3.fpDiv(rnd, z3.fpAdd(rnd, z3.fpMul(rnd, z3.fpNeg(r), k), s), one_minus_kk)


def replay_fp():
    f64, rnd = z3.Float64(), z3.RNE()
    fp = lambda x: z3.FPVal(x, f64)
    same = lambda expr, value: z3.is_true(z3.simplify(z3.fpEQ(expr, fp(value))))
    is_nan = lambda expr: z3.is_true(z3.simplify(z3.fpIsNaN(expr)))
    is_pos_finite = lambda expr: z3.is_true(z3.simplify(
        z3.And(z3.fpGT(expr, fp(0.0)), z3.Not(z3.fpIsInf(expr)), z3.Not(z3.fpIsNaN(expr)))))

    # 1. Old MaxAlpha at r = 2^600, p = 2^599 overflows r^2 - p^2 to NaN; new rationalized form is exact.
    r_big, p_big = 2.0**600, 2.0**599
    old_diff_big = z3.fpSub(rnd, z3.fpMul(rnd, fp(r_big), fp(r_big)),
                            z3.fpMul(rnd, fp(p_big), fp(p_big)))
    new_big = _fp_max_alpha(f64, rnd, r_big, p_big, 30.0)
    ref_base = _fp_max_alpha(f64, rnd, 2.0, 1.0, 30.0)
    expected_big = z3.fpMul(rnd, ref_base, fp(2.0**599))

    # 2. Old MaxAlpha at r = 2^-600, p = 2^-601 underflows negative; new form scales bit-for-bit.
    r_tiny, p_tiny, k = 2.0**-600, 2.0**-601, 1.0 / 30.0
    r_tiny2 = z3.fpMul(rnd, fp(r_tiny), fp(r_tiny))
    p_tiny2 = z3.fpMul(rnd, fp(p_tiny), fp(p_tiny))
    old_num_tiny = z3.fpAdd(rnd, z3.fpMul(rnd, fp(-r_tiny), fp(k)), z3.fpSqrt(rnd, fp(0.0)))
    new_tiny = _fp_max_alpha(f64, rnd, r_tiny, p_tiny, 30.0)
    expected_tiny = z3.fpMul(rnd, ref_base, fp(2.0**-601))

    # 3. Near-blocked r = 3, p = 3 - 2^-50 (#1777): the dispatch of MaxAlpha (r - p >= NearBlockedFraction * r) is false there, so the C# runs the scaled
    # form: positive and accurate (~30*gap); the closed form of the original code over-estimates it by more than 5 %.
    text = (ROOT / SOURCE).read_text(encoding='utf-8-sig')
    ordinary_min, ordinary_max, near_blocked_fraction, near_one_minus_k_squared = source_constants(text)
    r_nb = 3.0
    gap = 2.0**-50
    p_nb = r_nb - gap
    sterbenz_gap = z3.fpSub(rnd, fp(r_nb), fp(p_nb))
    def closed_side(rv, pv, ratio=30.0):
        # the dispatch of MaxAlpha, transcribed: r - p >= NearBlockedFraction * r and 1 - k * k >= NearOneMinusKSquared (k = 1 / ratio)
        k = z3.fpDiv(rnd, fp(1.0), fp(ratio))
        return z3.is_true(z3.simplify(z3.And(
            z3.fpGEQ(z3.fpSub(rnd, fp(rv), fp(pv)), z3.fpMul(rnd, fp(near_blocked_fraction), fp(rv))),
            z3.fpGEQ(z3.fpSub(rnd, fp(1.0), z3.fpMul(rnd, k, k)), fp(near_one_minus_k_squared)))))
    new_nb = _fp_max_alpha(f64, rnd, r_nb, p_nb, 30.0)
    approx_nb = 30.0 * gap
    nb_err = z3.fpAbs(z3.fpSub(rnd, new_nb, fp(approx_nb)))
    # (a 12.5 % case of #1777: r = 7, p one ulp below r, offset ratio 3)
    r_12, p_12 = 7.0, 7.0 - 2.0**-50
    old_12 = _fp_closed_form(f64, rnd, r_12, p_12, 3.0)
    new_12 = _fp_max_alpha(f64, rnd, r_12, p_12, 3.0)
    old_over = z3.fpSub(rnd, old_12, new_12)
    # just on the closed form's side of the threshold the two forms agree to 1e-8 (relative)
    p_thr = 3.0 * (1.0 - 2.0**-19)
    thr_closed = _fp_closed_form(f64, rnd, 3.0, p_thr, 30.0)
    thr_scaled = _fp_max_alpha(f64, rnd, 3.0, p_thr, 30.0)
    thr_diff = z3.fpAbs(z3.fpSub(rnd, thr_closed, thr_scaled))

    # 4. IntervalLowerBound avoids fa + fb overflow at 1e308 while staying <= (fa + fb - len) / 2.
    fa_big, fb_big, len_big = 1e308, 1e308, 1e307
    old_sum_big = z3.fpAdd(rnd, fp(fa_big), fp(fb_big))
    new_half_sum = z3.fpAdd(rnd, z3.fpMul(rnd, fp(0.5), fp(fa_big)), z3.fpMul(rnd, fp(0.5), fp(fb_big)))

    # 5. SafeLength subnormal component squaring: each square < 2^-1022 while sum >= 2^-1022.
    c_sub = 1.4142135623730951 * 2.0**-512
    c_sub2 = z3.fpMul(rnd, fp(c_sub), fp(c_sub))
    sum_3c2 = z3.fpAdd(rnd, z3.fpAdd(rnd, c_sub2, c_sub2), c_sub2)

    # 6. PolylineDistance dot underflow when len2 >= MinNormal (ab = 2^-510, qa = 2^-565 -> dot = 0.0).
    ab_x, qa_x = 2.0**-510, 2.0**-565
    ab_len2 = z3.fpMul(rnd, fp(ab_x), fp(ab_x))
    dot_under = z3.fpMul(rnd, fp(qa_x), fp(ab_x))

    # 7. estimate() division order: EstimateDensity * total overflows at 1e308 while (total / alpha) / alpha stays finite.
    tot_big, alpha_big, density = 1e308, 1e100, 12.0
    old_est_num = z3.fpMul(rnd, fp(density), fp(tot_big))
    new_est = z3.fpMul(rnd, fp(density), z3.fpDiv(rnd, z3.fpDiv(rnd, fp(tot_big), fp(alpha_big)), fp(alpha_big)))

    # 8. Adjacent doubles at 1e14: midpoint 0.5*a + 0.5*b collapses onto an endpoint.
    x0 = 1e14
    x1 = math.nextafter(x0, math.inf)
    mid = z3.fpAdd(rnd, z3.fpMul(rnd, fp(0.5), fp(x0)), z3.fpMul(rnd, fp(0.5), fp(x1)))

    checks = {
        'old_max_alpha_overflows_to_nan_while_new_scales_bit_for_bit_at_2p600':
            is_nan(old_diff_big) and Fraction(p_big) / Fraction(r_big) == Fraction(1, 2)
            and is_pos_finite(new_big) and z3.is_true(z3.simplify(z3.fpEQ(new_big, expected_big))),
        'old_max_alpha_underflows_negative_while_new_scales_bit_for_bit_at_2m600':
            same(r_tiny2, 0.0) and same(p_tiny2, 0.0)
            and z3.is_true(z3.simplify(z3.fpLT(old_num_tiny, fp(0.0))))
            and is_pos_finite(new_tiny) and z3.is_true(z3.simplify(z3.fpEQ(new_tiny, expected_tiny))),
        'near_blocked_dispatch_runs_the_scaled_form_and_it_avoids_cancellation':
            same(sterbenz_gap, gap) and Fraction(r_nb) - Fraction(p_nb) == Fraction(gap)
            and not closed_side(r_nb, p_nb) and closed_side(3.0, p_thr)
            and z3.is_true(z3.simplify(z3.fpLT(nb_err, fp(1e-9 * approx_nb)))),
        'closed_form_over_estimates_alpha_near_the_blocked_limit_issue_1777':
            z3.is_true(z3.simplify(z3.fpGT(old_over, z3.fpMul(rnd, fp(0.05), new_12)))) and not closed_side(r_12, p_12, 3.0)
            and not closed_side(3.0, 1.0, 1.0 + 2.0**-50),
        'closed_form_and_scaled_form_agree_to_1e_8_at_the_threshold':
            z3.is_true(z3.simplify(z3.fpLT(thr_diff, z3.fpMul(rnd, fp(1e-8), thr_scaled)))),
        'ordinary_range_constants_are_2_pow_pm100_and_the_thresholds_are_2_pow_m20_and_2_pow_m10':
            ordinary_min == 2.0**-100 and ordinary_max == 2.0**100 and near_blocked_fraction == 2.0**-20
            and near_one_minus_k_squared == 2.0**-10,
        'lemma_the_error_formula_of_the_comment_at_both_thresholds_is_below_the_bound_safety_margin':
            # arithmetic on the formula of the C# comment at NearBlockedFraction (not derived here): relative error <= 4 eps / ((1 - k^2) delta),
            # evaluated at the two thresholds delta = NearBlockedFraction, 1 - k^2 = NearOneMinusKSquared, against 1 - BoundSafety
            Fraction(4) * Fraction(2)**-52 / (Fraction(near_one_minus_k_squared) * Fraction(near_blocked_fraction)) < Fraction(1, 1000),
        'interval_lower_bound_avoids_fa_plus_fb_overflow':
            same(old_sum_big, math.inf) and same(new_half_sum, 1e308),
        'safe_length_4x_min_normal_catches_subnormal_component_squares':
            z3.is_true(z3.simplify(z3.fpLT(c_sub2, fp(2.0**-1022))))
            and z3.is_true(z3.simplify(z3.fpGEQ(sum_3c2, fp(2.0**-1022))))
            and z3.is_true(z3.simplify(z3.fpLT(sum_3c2, fp(4.0 * 2.0**-1022)))),
        'polyline_distance_dot_underflows_even_when_len2_is_normal':
            same(ab_len2, 2.0**-1020) and same(dot_under, 0.0),
        'estimate_dividing_before_density_avoids_overflow':
            same(old_est_num, math.inf) and is_pos_finite(new_est),
        'adjacent_double_midpoint_stalls_on_endpoint':
            z3.is_true(z3.simplify(z3.Or(z3.fpEQ(mid, fp(x0)), z3.fpEQ(mid, fp(x1))))) and x1 > x0,
    }
    witnesses = {
        'overflow_max_alpha': {'r': r_big, 'p': p_big},
        'underflow_max_alpha': {'r': r_tiny, 'p': p_tiny, 'k': k},
        'near_blocked': {'r': r_nb, 'p': p_nb, 'gap': gap, 'threshold_p': p_thr, 'over_estimate': {'r': r_12, 'p': p_12, 'ratio': 3.0}},
        'interval_overflow': {'fa': fa_big, 'fb': fb_big, 'len': len_big},
        'safe_length_subnormal_sq': {'c': c_sub},
        'dot_underflow': {'ab_x': ab_x, 'qa_x': qa_x},
        'estimate_overflow': {'total': tot_big, 'alpha': alpha_big, 'density': density},
        'adjacent_midpoint': {'x0': x0, 'x1': x1},
    }
    return checks, witnesses


def run(timeout_ms=8000):
    source_contract(SOURCE, ANCHORS)
    rows = (
        barycentric_and_clearance_obligations(timeout_ms)
        + max_alpha_obligations(timeout_ms)
        + interval_rounding_obligations(timeout_ms)
        + lipschitz_interval_obligations(timeout_ms)
    )
    replays, witnesses = replay_fp()
    result = report(rows, replays=replays, witnesses=witnesses)
    result['passed'] &= all(replays.values())
    return result


if __name__ == '__main__':
    raise SystemExit(main(run))
