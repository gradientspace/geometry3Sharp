"""Local SMT checks for DMesh edge flips, winding decisions and batch queries.

What is shown. Each `unsat` row is an obligation on a hand-written model of the C# named in its pilot. The rows
read their constants from the C# text where that is cheap (the Spread3 and Spread2 masks, the block size); the
rest of each model is a transcription whose drift is caught by the source anchors (`source_contract`). Every
`unsat` row that is not a `lemma_*` has at least one `<name>__mutant_*` row: the same obligation rebuilt on a
model with one change of the code (slot order, a dropped owner update, an unsorted diagonal, a changed mask,
...), which must be `sat`. The unit test enforces this pairing. Each `unsat` obligation with premises has its own
`premises_satisfiable__<name>` row (generated, sat), so none holds only because its premises are contradictory.
The two flip rows `lemma_vertex_edge_lists_match_new_diagonal` and `lemma_stored_diagonal_endpoints_are_sorted` are true by
the model's own definition of the new diagonal (they are lemmas, their mutants only show that the definition is not
vacuous); the code is tied to the model only by the anchors. `lemma_q10_can_leave_ten_bit_domain` is a hand argument
run in a (5, 6) float format: it does not prove the binary64 conversion, and `MathUtil.ToIntSaturating` is not pinned.

What is not shown. The early return `Failed_HitValenceLimit` of FlipEdge and SetTriangle (a vertex count is a short, #1684) is a refusal before any change and is not modelled: the flip rows are about the successful path. Spans that are anchored but not modelled are only drift detectors: `Array.Sort(keys, order)`
returns a permutation of `order` (assumed, not modelled), the exact ray behind `cull_outside` certifies that a point is
outside a closed mesh (assumed), winding numbers do not wrap int32 (a premise of the `add` rows), and `IntersectBatch`
and `RunRays` are neither pinned nor modelled. Real-arithmetic rows are over the reals or bit vectors as stated;
the Unit rows use binary64 comparisons with a free quotient and the Q10 rows a (5, 6) float format (power-of-two scaling and truncation do not depend on the significand width).
"""
import re

import z3 as z

from check_pilot_obligations import check_expr, main, report, source_contract
from check_pilot_obligations import ROOT

F = z.Float64()
RN = z.RNE()

EDGE_PATH = 'mesh/DMesh3_edge_operators.cs'
EDGE_ANCHORS = [
    ('public MeshResult FlipEdge(int eab', 'void debug_fail(',
     'd596df0daf8e10416e85a63d7f6d291818b9468baeca729b0beec3526d75f8c5'),
    ('void set_triangle(int tid', 'int add_edge(',
     '1f1be50a8ee2f4c0b578064c4e75bd0ce990c95a4d55115d919938b952d596d9'),
    ('int replace_edge_triangle(', 'int replace_triangle_edge(',
     '1b80f012439d0101b8554065436d2a1e4b9d77dd408d641b6131c76b13a175ab'),
    ('void set_edge_vertices(', 'int replace_edge_vertex(',
     '1b9e6282bd7212a4951435a1d69cf13dc3c879a6debf6d834cc36598b953ccd2'),
]
WINDING_PATH = 'mesh_ops/ExactMeshBoolean.cs'
WINDING_ANCHORS = [
    ('bool inside(int[] winding,', 'internal bool InsideOf(',
     'b2ea2cdb82d8334efd27643e7d8ae4c846e608ea4138cecdc6e6c6a623185da3'),
    ('Action<int, int> add = (m, d)', 'var openInputs =',
     '9c439ee817a73b14da5e6b02c23c0f5b8520013794dcc7d91a2871f553f657ec'),
    ('foreach (int m in touched) {\n                    winding[m] = 0;', 'classifiedWithoutEffect =',
     '125c428ba108574d4036281c08223b33bea564f11a27e39a21aef62c2107ef55'),
    ('if (CullOutsideA && WindingPredicate is null', 'arr.Compute();',
     'fa4d2ec09d93e763f3a9df1aa74c21874b8abe3c12c3e4821a272fc5d4370d6b'),
]
BATCH_PATH = 'spatial/MeshBatchQueries.cs'
BATCH_ANCHORS = [
    ('const int BlockSize =', 'public static BatchStatus IntersectBatch(',
     '5837ed9d4679e7653d90d27a708d762cb68d3235e2dec3b03f78808e70773630'),
    ('static BatchStatus Execute(', 'static double HitParameter(',
     '549f0fc2a322d703ac4a0bfc504fddcd8a348a6f10deed2dbd813bdaffbcae06'),
    ('static ulong[] RayKeys(', 'static ulong[] PointKeys(',
     'de7f0a2ad321dc90e4253b2549b0766c5f75f39d9f1ff048008fddf9da2f3206'),
    ('static double Unit(', 'static ulong Morton3(',
     '88acbc3d4be1cd7318be9995d9d351630a5b7bc3b1803e30f6282e164f2bc680'),
    ('static ulong Morton3(', '\n    }',
     '59a67cbc51d60b199545b6593c45fe75a4053b2d63da32d99c9f3255eff7bbad'),
]


def rows_of(timeout_ms, items):
    """Check every item; an unsat obligation with premises also gets a `premises_satisfiable__<name>` row (sat)."""
    rows = []
    for name, premises, goal, expected in items:
        row = check_expr(name, premises, goal, expected, timeout_ms)
        row['has_premises'] = bool(premises)
        rows.append(row)
        if expected == 'unsat' and premises and '__mutant_' not in name:
            rows.append(check_expr(f'premises_satisfiable__{name}', [], z.And(*premises), 'sat', timeout_ms))
    return rows


def paired(name, premises, goal_of, timeout_ms, mutants):
    """An unsat obligation on the model and, for each mutant model, the same obligation, which must be sat."""
    items = [(name, premises, goal_of(None), 'unsat')]
    items += [(f'{name}__mutant_{label}', premises, goal_of(label), 'sat') for label in mutants]
    return items


# ---- DMesh3.FlipEdge -------------------------------------------------------------------------------------------

def same_edge(pair, other):
    a, b = pair
    x, y = other
    return z.Or(z.And(a == x, b == y), z.And(a == y, b == x))


def triangle_edges(triangle):
    a, b, c = triangle
    return [(a, b), (b, c), (c, a)]


def replace_owner(pair, old, new, overwrite=False):
    first, second = pair
    if overwrite:       # mutant: the outside owner is overwritten too
        return new, new
    return z.If(first == old, new, first), z.If(first == old, second, new)


class Flip:
    """The successful flip of an already valid oriented two-face neighborhood, with optional one-change mutants."""

    def __init__(self, mutant=None):
        self.a, self.b, self.c, self.d, self.t0, self.t1 = z.Ints('a b c d t0 t1')
        a, b, c, d, t0, t1 = self.a, self.b, self.c, self.d, self.t0, self.t1
        self.external = z.Ints('other_bc other_ca other_ad other_db')
        self.first = z.Bools('bc_first ca_first ad_first db_first')
        self.valid = [z.Distinct(a, b, c, d), z.Distinct(t0, t1), t0 >= 0, t1 >= 0]
        self.valid += [v >= 0 for v in (a, b, c, d)]
        self.valid += [z.And(owner >= -1, owner != t0, owner != t1, z.Implies(owner == -1, first))
                       for owner, first in zip(self.external, self.first)]
        old_owners = [t0, t0, t1, t1]
        outer = [(z.If(first, local, other), z.If(first, other, local))
                 for first, local, other in zip(self.first, old_owners, self.external)]
        ebc, eca, ead, edb = outer
        self.edb = edb
        # source: the stored diagonal is sorted (set_edge_vertices)
        self.diagonal = (c, d) if mutant == 'unsorted_diagonal' else (z.If(c < d, c, d), z.If(c < d, d, c))
        self.endpoints = [self.diagonal, (b, c), (c, a), (a, d), (d, b)]
        eca_new = eca if mutant == 'drop_replace_owner_eca' else replace_owner(eca, t0, t1, mutant == 'overwrite_outside')
        self.new_owners = [(t0, t1), ebc, eca_new, ead, replace_owner(edb, t1, t0)]
        self.old_faces = [(a, b, c), (b, a, d)]
        self.new_faces = [(c, d, b), (c, d, a) if mutant == 'reversed_second_face' else (d, c, a)]
        # the slot order of set_triangle_edges in the source: new triangle t0 uses edge slots (0, 4, 1), t1 (0, 2, 3)
        self.order = [(0, 1, 4), (0, 2, 3)] if mutant == 'slot_order' else [(0, 4, 1), (0, 2, 3)]
        self.refcount_deltas = ((a, 1 if mutant == 'refcount_sign' else -1), (b, -1), (c, 1), (d, 1))
        self.stale_lists = mutant == 'stale_vertex_lists'

    def slot_mismatch(self):
        out = []
        for face, slots in zip(self.new_faces, self.order):
            out += [z.Not(same_edge(self.endpoints[key], expected))
                    for key, expected in zip(slots, triangle_edges(face))]
        return z.Or(*out)

    def ownership_mismatch(self):
        out = []
        for face, tri in zip(self.new_faces, (self.t0, self.t1)):
            edges = triangle_edges(face)
            for key, (front, back) in enumerate(self.new_owners):
                expected = z.Or(*(same_edge(self.endpoints[key], edge) for edge in edges))
                out.append(expected != z.Or(front == tri, back == tri))
        return z.Or(*out)

    def outer_owner_lost(self):
        return z.Or(*(z.And(other != slots[0], other != slots[1])
                      for other, slots in zip(self.external, self.new_owners[1:])))

    def refcount_mismatch(self):
        out = []
        for v, delta in self.refcount_deltas:
            old = z.Sum([z.If(z.Or(*(v == p for p in face)), 1, 0) for face in self.old_faces])
            new = z.Sum([z.If(z.Or(*(v == p for p in face)), 1, 0) for face in self.new_faces])
            out.append(z.Or(old + delta != new, new < 1))
        return z.Or(*out)

    def orientation_mismatch(self):
        a, b, c, d = self.a, self.b, self.c, self.d
        old_outer = [(b, c), (c, a), (a, d), (d, b)]
        new_outer = [edge for face in self.new_faces for edge in triangle_edges(face)[1:]]
        return z.Or(*(z.Not(z.Or(*(z.And(x == u, y == v) for u, v in new_outer))) for x, y in old_outer))

    def vertex_lists_mismatch(self):
        vertex = z.Int('vertex_query')
        before = z.Or(vertex == self.a, vertex == self.b)
        after = before if self.stale_lists else z.Or(z.And(before, vertex != self.a, vertex != self.b),
                                                     vertex == self.c, vertex == self.d)
        return after != z.Or(vertex == self.diagonal[0], vertex == self.diagonal[1])

    def unsorted(self):
        return self.diagonal[0] >= self.diagonal[1]


def mesh_flip(timeout_ms):
    source_contract(EDGE_PATH, EDGE_ANCHORS)
    base = Flip()
    items = [('valid_flip_neighborhood_premises_satisfiable', base.valid, z.And(*base.first), 'sat')]
    for name, goal, mutants in (
            ('wrong_cyclic_triangle_edge_slot', Flip.slot_mismatch, ['slot_order']),
            ('reciprocal_edge_triangle_incidence_differs', Flip.ownership_mismatch, ['drop_replace_owner_eca']),
            ('outside_triangle_owner_lost', Flip.outer_owner_lost, ['overwrite_outside']),
            ('lemma_vertex_edge_lists_match_new_diagonal', Flip.vertex_lists_mismatch, ['stale_vertex_lists']),
            ('lemma_stored_diagonal_endpoints_are_sorted', Flip.unsorted, ['unsorted_diagonal']),
            ('vertex_reference_count_update_differs', Flip.refcount_mismatch, ['refcount_sign']),
            ('outer_edge_direction_changes', Flip.orientation_mismatch, ['reversed_second_face'])):
        items.append((name, base.valid, goal(base), 'unsat'))
        for label in mutants:
            model = Flip(label)
            items.append((f'{name}__mutant_{label}', model.valid, goal(model), 'sat'))
    return report(rows_of(timeout_ms, items))


# ---- winding decisions -----------------------------------------------------------------------------------------

INT32 = 2**31


def winding_decisions(timeout_ms):
    source_contract(WINDING_PATH, WINDING_ANCHORS)
    items = []

    # (1) add / reset on one arbitrary index: the sparse invariant "untouched => 0". int32 non-wrap is a premise.
    changed, i, value, delta, entries = z.Ints('updated_mesh mesh_index value delta entries')
    flag = z.Bool('touched_flag')
    pre = [z.Implies(z.Not(flag), value == 0), entries == z.If(flag, 1, 0),
           -INT32 <= value, value < INT32, -INT32 <= value + delta, value + delta < INT32]
    hits = i == changed

    def add_goal(mutant):
        value_after = z.If(hits, value + delta, value)
        flag_after = flag if mutant == 'touch_flag_not_set' else z.Or(hits, flag)
        entries_after = z.If(z.And(hits, z.Not(flag)), entries + 1, entries)
        return z.Or(z.And(z.Not(flag_after), value_after != 0), entries_after != z.If(flag_after, 1, 0))

    def reset_goal(mutant):
        value_after = z.If(hits, value + delta, value)
        flag_after = z.Or(hits, flag)
        return (value_after if mutant == 'no_reset_to_zero' else z.If(flag_after, 0, value_after)) != 0

    def contribution_goal(mutant):
        positive = z.If(value > 0, 1, 0)
        sparse = z.If(flag, 1, 0) if mutant == 'counts_flag_not_positive' else z.If(z.And(flag, value > 0), 1, 0)
        return sparse != positive

    items.append(('add_premises_satisfiable', pre, z.And(flag, value > 0, hits), 'sat'))
    items += paired('add_can_lose_touch_invariant', pre, add_goal, timeout_ms, ['touch_flag_not_set'])
    items += paired('reset_can_leave_nonzero_value', pre, reset_goal, timeout_ms, ['no_reset_to_zero'])
    items += paired('sparse_index_contribution_differs_from_dense', pre, contribution_goal, timeout_ms,
                    ['counts_flag_not_positive'])

    # (2) the built-in decisions of `inside` on a sparse vector against the dense Boolean specification
    w = z.Ints('w0 w1 w2 w3 w4')
    marked = z.Bools('touch0 touch1 touch2 touch3 touch4')
    sparse = [z.Implies(z.Not(m), v == 0) for m, v in zip(marked, w)]
    positives = [v > 0 for v in w]
    count = z.Sum([z.If(z.And(m, p), 1, 0) for m, p in zip(marked, positives)])
    reference = (z.Or(*positives), z.And(*positives), z.And(positives[0], z.Not(z.Or(*positives[1:]))))

    def decisions(mutant):
        intersection = count >= len(w) - 1 if mutant == 'intersection_count_ge_len_minus_1' else count == len(w)
        difference = z.And(positives[0], count >= 1) if mutant == 'difference_count_ge_1' else z.And(positives[0], count == 1)
        return (count > 0, intersection, difference)

    items.append(('sparse_premises_satisfiable', sparse, z.And(marked[0], positives[0]), 'sat'))
    items += paired('sparse_and_dense_decisions_differ', sparse,
                    lambda m: z.Or(*(x != y for x, y in zip(decisions(m), reference))), timeout_ms,
                    ['intersection_count_ge_len_minus_1', 'difference_count_ge_1'])

    # (3) the logical cull of the built-in Difference/Intersection: `against` holds the closed meshes m with
    # (m == 0 || Intersection); a point certified outside one of them (winding not positive) is dropped.
    exact = z.Bools('exact0 exact1 exact2 exact3 exact4')
    is_intersection = z.Bool('operation_is_intersection')
    pos = z.Bools('pos0 pos1 pos2 pos3 pos4')

    def in_against(m, mutant):
        # source: for (m = 0; m < count && (m == 0 || Operation == Intersection); ++m) if (ExactWinding[m]) against.Add(m)
        if mutant == 'cull_difference_against_all' or m == 0:
            return exact[m]
        return z.And(exact[m], is_intersection)

    def cull_removes_kept(mutant):
        culled = z.Or(*(z.And(in_against(m, mutant), z.Not(pos[m])) for m in range(5)))
        kept = z.If(is_intersection, z.And(*pos), z.And(pos[0], z.Not(z.Or(*pos[1:]))))
        return z.And(culled, kept)

    items.append(('cull_premises_satisfiable', [], z.And(exact[0], z.Not(pos[0]), is_intersection), 'sat'))
    items += paired('cull_can_remove_a_kept_point', [], cull_removes_kept, timeout_ms, ['cull_difference_against_all'])
    return report(rows_of(timeout_ms, items))


# ---- batch Morton keys and block scheduling --------------------------------------------------------------------

def stages_of(name, width_hex=True):
    """The (shift, mask) stages of Spread3 / Spread2 and the initial mask, parsed from the C# text."""
    text = (ROOT / BATCH_PATH).read_text(encoding='utf-8-sig')
    start = text.index(f'static ulong {name}(ulong v)')
    body = text[start:text.index('return v;', start)]
    initial = int(re.search(r'v &= (0x[0-9a-fA-F]+)', body).group(1), 16)
    stages = tuple((int(s), int(m.rstrip('UL'), 16))
                   for s, m in re.findall(r'v = \(v \| v << (\d+)\) & (0x[0-9a-fA-F]+U?L?)', body))
    return initial, stages


def spread(value, initial, stages):
    value &= initial
    for shift, mask in stages:
        value = (value | value << shift) & mask
    return value


def place_bits(value, source_width, spacing, offset=0):
    """Independent slow reference: move one input bit at a time."""
    result = z.BitVecVal(0, 64)
    for bit in range(source_width):
        result |= z.ZeroExt(63, z.Extract(bit, bit, value)) << (spacing * bit + offset)
    return result


def batch_morton(timeout_ms):
    source_contract(BATCH_PATH, BATCH_ANCHORS)
    init3, stages3 = stages_of('Spread3')
    init2, stages2 = stages_of('Spread2')
    assert init3 == 0x3ff and len(stages3) == 4 and init2 == 0xffffffff and len(stages2) == 5, 'review the Spread parser'
    items = []
    value = z.BitVec('spread_input', 64)
    ox, oy, oz, dx, dy, dz = z.BitVecs('ox oy oz dx dy dz', 64)

    def mutate(stages, mutant, label):
        if mutant != label:
            return stages
        return (*stages[:-1], (stages[-1][0], stages[-1][1] & ~1))

    def spread3_goal(mutant):
        return spread(value, init3, mutate(stages3, mutant, 'drop_spread3_low_bit')) != place_bits(value, 10, 3)

    def spread2_goal(mutant):
        return spread(value, init2, mutate(stages2, mutant, 'drop_spread2_low_bit')) != place_bits(value, 32, 2)

    def morton6(mutant):
        c_shift = 3 if mutant == 'morton3_z_shifted_by_3' else 2
        st3 = mutate(stages3, mutant, 'drop_spread3_low_bit')

        def morton3(coords):
            a, b, c = [spread(v, init3, st3) for v in coords]
            return a | b << 1 | c << c_shift
        return (spread(morton3((ox, oy, oz)), init2, stages2)
                | spread(morton3((dx, dy, dz)), init2, stages2) << 1)

    reference = z.BitVecVal(0, 64)
    for offset, component in enumerate((ox, dx, oy, dy, oz, dz)):
        reference |= place_bits(component, 10, 6, offset)

    items += paired('spread3_differs_from_bit_placement', [], spread3_goal, timeout_ms, ['drop_spread3_low_bit'])
    items += paired('spread2_differs_from_bit_placement', [], spread2_goal, timeout_ms, ['drop_spread2_low_bit'])
    items += paired('morton6_differs_from_direct_bit_placement', [], lambda m: morton6(m) != reference, timeout_ms,
                    ['drop_spread3_low_bit'])
    items += paired('morton6_can_set_a_bit_above_bit_59', [], lambda m: z.Extract(63, 60, morton6(m)) != 0, timeout_ms,
                    ['morton3_z_shifted_by_3'])

    # Unit (binary64): returns 0.5 for a degenerate extent e and for a NaN quotient u, then clamps to [0, 1]. The quotient u
    # is left free (any binary64 value, NaN and infinities included), so the claim is about the branches, not the division.
    e, u = z.FPs('unit_extent unit_quotient', F)
    zero, one, half = (z.FPVal(x, F) for x in (0, 1, 0.5))

    def unit(mutant):
        after_nan = u if mutant == 'nan_passed_through' else z.If(z.fpIsNaN(u), half, u)
        low = after_nan if mutant == 'lower_clamp_removed' else z.If(z.fpLT(after_nan, zero), zero, after_nan)
        return z.If(z.Not(z.fpGT(e, zero)), half, z.If(z.fpGT(low, one), one, low))

    items += paired('unit_can_leave_unit_interval', [],
                    lambda m: z.Not(z.And(z.fpGEQ(unit(m), zero), z.fpLEQ(unit(m), one))), timeout_ms,
                    ['nan_passed_through', 'lower_clamp_removed'])

    # Q10 = Math.Min(1023, ToIntSaturating(x * 1024)) for any x in [0, 1] (the range that Unit returns, previous rows).
    # u * 1024 is an exact power-of-two scaling and the conversion a truncation toward zero, whatever the significand
    # width, so the row runs in a (5, 6) format: the binary64 version of this row costs seconds in the solver.
    small = z.FPSort(5, 6)
    x = z.FP('q10_x', small)
    x_range = [z.fpGEQ(x, z.FPVal(0, small)), z.fpLEQ(x, z.FPVal(1, small))]

    def q10(mutant):
        quantized = z.fpToSBV(z.RTZ(), z.fpMul(RN, x, z.FPVal(1024, small)), z.BitVecSort(32))
        return quantized if mutant == 'min_1023_removed' else z.If(quantized < 1023, quantized, z.BitVecVal(1023, 32))

    items.append(('lemma_q10_premises_satisfiable', x_range, q10(None) == 1023, 'sat'))
    items += paired('lemma_q10_can_leave_ten_bit_domain', x_range, lambda m: z.Or(q10(m) < 0, q10(m) > 1023), timeout_ms,
                    ['min_1023_removed'])

    # Block scheduling of Execute: blocks = (int)(((long)n + BlockSize - 1) / BlockSize); block b visits
    # [b * BlockSize, min(n, (b + 1) * BlockSize)).
    text = (ROOT / BATCH_PATH).read_text(encoding='utf-8-sig')
    block_size = int(re.search(r'const int BlockSize = (\d+);', text).group(1))
    max_int = 2**31 - 1
    n, i, b1, b2 = z.Ints('query_count loop_index first_block second_block')
    num = [n >= 0, n <= max_int]
    domain = num + [0 <= i, i < n]

    def count_of(mutant):
        if mutant == 'floor_block_count':
            return n / block_size
        if mutant == 'block_count_rounds_up_twice':
            return (n + block_size) / block_size
        return (n + block_size - 1) / block_size

    def visited(block, mutant):
        upper = i <= (block + 1) * block_size if mutant == 'inclusive_block_end' else i < (block + 1) * block_size
        return z.And(0 <= block, block < count_of(mutant), block * block_size <= i, upper)

    items.append(('block_premises_satisfiable', domain, visited(i / block_size, None), 'sat'))
    items += paired('valid_loop_index_is_not_in_its_block', domain,
                    lambda m: z.Not(visited(i / block_size, m)), timeout_ms, ['floor_block_count'])
    items += [(name, domain + [visited(b1, m), visited(b2, m)], b1 != b2, ex)
              for name, m, ex in (('two_blocks_can_visit_same_index', None, 'unsat'),
                                  ('two_blocks_can_visit_same_index__mutant_inclusive_block_end', 'inclusive_block_end', 'sat'))]
    items += paired('valid_block_start_can_overflow_int32', num + [0 <= b1], lambda m: z.And(
        b1 < count_of(m), z.Or(b1 * block_size < 0, b1 * block_size >= n, b1 * block_size > max_int)),
        timeout_ms, ['block_count_rounds_up_twice'])
    return report(rows_of(timeout_ms, items))


PILOTS = dict(mesh_flip=mesh_flip, winding_decisions=winding_decisions, batch_morton=batch_morton)
