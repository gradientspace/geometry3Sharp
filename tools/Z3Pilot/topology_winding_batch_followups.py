"""Boundary obligations for edge flips, winding culling and cancelled batches.

What is checked, by kind:

* ``lemma_*`` rows are real-arithmetic or finite-model facts that do not read a constant or operator from the C#
  (they hold for any threshold); they say what the argument needs, not that the code is right.
* The other rows read a constant, an operator or a guard from the pinned C# text (the model is rebuilt from the text),
  and each unsat row has a ``<name>_control_*`` row that rebuilds the model from a one-change copy of that text and
  must come out sat (the unit test enforces the pairing).
* ``source_text_check_*`` rows are source-text checks, not proofs: the arithmetic behind them is two lines (x + 1 <= K
  against x + 1 > K), and their strength is that the operator, the constant and the guarded vertices are read from the
  pinned text and that every mutated copy of the text turns the row sat.
* Pinned code that no row models (``RefCountVector.increment``, ``SortedOrder``) is pinned for drift detection only.

Assumptions not shown here: a stored vertex count is a ``short`` that FlipEdge increments once per receiving vertex
(the pinned FlipEdge text is the only link); the culling boxes enclose each triangle's exact geometry; ``SortedOrder``
returns a permutation; ``CancellationToken`` never goes from cancelled back to running. The obligations are over the
integers and reals, the winding classification itself and the exactness of the boxes are outside the proof.
"""
import re

import z3

from check_pilot_obligations import ROOT, check_expr, report, source

SHORT_MAX = 2**15 - 1

ANCHORS = [
    ('core/RefCountVector.cs', 'public int increment(', 'public void decrement(',
     'b36a21df3cff492da1c146595d3da942feb9d6a7589e19243d23b1d2374c43b2'),
    ('mesh/DMesh3.cs', 'internal bool vertex_refs_fit(', 'public virtual void BeginUnsafeVerticesInsert',
     '4cecbeda8ed248a0a4c3c795c4190bc89a05fd769b5d579049ce9771511c5219'),
    ('mesh/DMesh3_edge_operators.cs', 'public MeshResult FlipEdge(int eab', 'void debug_fail(',
     'd596df0daf8e10416e85a63d7f6d291818b9468baeca729b0beec3526d75f8c5'),
    ('mesh_ops/ExactMeshArrangement.cs', 'void cull(List<AxisAlignedBox3d>[]', 'internal int CullTests',
     '349c16fc1e938b6a926d050701596313f688e7c7a9c69897d2035c294b8cfc4c'),
    ('mesh_ops/ExactMeshArrangement.cs', 'static bool overlaps(double[] b, int i', '[ThreadStatic] static int[] queryStack',
     'fbc751949850c3bf7788105abb3a983b3e9ef138fb5d273b44ac67edade4d52f'),
    ('mesh_ops/ExactMeshArrangement.cs', 'public bool Any(AxisAlignedBox3d query)', '/// <summary> call f for every box',
     '172a3efd48dbfcad1e36aa7e410c79dc7428ad939f11c57a3e0ce6c65e9255af'),
    ('spatial/MeshBatchQueries.cs', 'const int BlockSize =', 'public static BatchStatus IntersectBatch',
     '5837ed9d4679e7653d90d27a708d762cb68d3235e2dec3b03f78808e70773630'),
    ('spatial/MeshBatchQueries.cs', 'static BatchStatus Execute(', 'internal static int[] RayOrder(',
     '84084e6c2e38acef84766ca0f75c1a7b86a2b8b060c5484d42013e656e79a504'),
    ('spatial/MeshBatchQueries.cs', 'static int[] SortedOrder(', 'static double HitParameter(',
     'ad799dbb5a99231ad036db2a1052ecd3d6f311f32b5ed98cbbe57e62c1ad3640'),
]


def text_of(path, start, end):
    t = (ROOT / path).read_text(encoding='utf-8-sig')
    left = t.index(start)
    return t[left:t.index(end, left + len(start))]


def anchor(path, start):
    return next(a for a in ANCHORS if a[0] == path and a[1] == start)


def span(path, start):
    a = anchor(path, start)
    return text_of(path, a[1], a[2])


def source_contract():
    for a in ANCHORS:
        source(*a)


def row(name, premises, goal, expected, timeout_ms):
    result = check_expr(name, premises, goal, expected, timeout_ms)
    solver = z3.Solver()
    solver.add(*premises)
    result['assumptions_result'] = str(solver.check())
    return result


# ---------------------------------------------------------------- flip refcount capacity

def parse_fit(text):
    m = re.search(r'rawRefCount\(vid\)\s*\+\s*add\s*(<=|<)\s*short\.MaxValue(?:\s*\+\s*(\d+))?', text)
    if not m:
        raise ValueError('vertex_refs_fit: unknown form, review the model')
    return m.group(1), int(m.group(2) or 0)


def parse_flip_guards(flip_text):
    """The (vertex, add) pairs that FlipEdge tests before its first topology change; it must return Failed_HitValenceLimit."""
    head = flip_text[:flip_text.index('set_triangle(')]
    m = re.search(r'if\s*\(([^;]*?)\)\s*return MeshResult\.Failed_HitValenceLimit;', head, re.S)
    if not m:
        return set()
    return {(v, int(a)) for v, a in re.findall(r'vertex_refs_fit\((\w+),\s*(\d+)\)\s*==\s*false', m.group(1))}


def refcount_rows(timeout_ms, fit_text=None, flip_text=None, prefix=''):
    fit_text = fit_text or span('mesh/DMesh3.cs', 'internal bool vertex_refs_fit(')
    flip_text = flip_text or span('mesh/DMesh3_edge_operators.cs', 'public MeshResult FlipEdge(int eab')
    op, extra = parse_fit(fit_text)
    guards = parse_flip_guards(flip_text)
    limit = SHORT_MAX + extra
    c, d = z3.Ints('c_count d_count')
    valid = [c >= 1, c <= SHORT_MAX, d >= 1, d <= SHORT_MAX]

    def fit(v, add):
        return v + add <= limit if op == '<=' else v + add < limit

    premises = list(valid)
    for name, var in (('c', c), ('d', d)):
        if (name, 1) in guards:
            premises.append(fit(var, 1))
    # The flip gives c and d one more triangle each; a stored count above short.MaxValue wraps.
    wraps = z3.Or(c + 1 > SHORT_MAX, d + 1 > SHORT_MAX)
    return [row(prefix + 'source_text_check_flip_guards_c_and_d_at_short_max', premises, wraps, 'unsat', timeout_ms)]


def refcount_obligations(timeout_ms):
    rows = refcount_rows(timeout_ms)
    flip = span('mesh/DMesh3_edge_operators.cs', 'public MeshResult FlipEdge(int eab')
    fit = span('mesh/DMesh3.cs', 'internal bool vertex_refs_fit(')
    base = 'source_text_check_flip_guards_c_and_d_at_short_max'
    # One-change copies of the source text.
    no_d = flip.replace(' || vertex_refs_fit(d, 1) == false', '', 1)
    no_c = flip.replace('vertex_refs_fit(c, 1) == false || ', '', 1)
    loose = fit.replace('<= short.MaxValue', '<= short.MaxValue + 1', 1)
    for label, kw in (('no_guard_for_d', dict(flip_text=no_d)), ('no_guard_for_c', dict(flip_text=no_c)),
                      ('limit_one_above_short_max', dict(fit_text=loose))):
        assert (kw.get('flip_text') or kw.get('fit_text')) not in (flip, fit), label
        control = refcount_rows(timeout_ms, prefix=base + '_control_' + label + ':', **kw)[0]
        control['name'] = base + '_control_' + label
        control['expected'] = 'sat'
        rows.append(control)
    # 16-bit lemma: an increment of a positive stored short is exact unless the count is short.MaxValue.
    x = z3.BitVec('stored_count', 16)
    rows.append(row('lemma_short_increment_wraps_exactly_at_short_max', [x > 0],
                    z3.Xor(z3.SignExt(1, x + 1) != z3.SignExt(1, x) + 1, x == SHORT_MAX), 'unsat', timeout_ms))
    return rows


# ---------------------------------------------------------------- winding culling

def parse_overlap_ops(text):
    """The comparison operators of `overlaps` for each axis: (low-side test op, high-side test op)."""
    m = re.search(r'return\s*!\(\s*b\[o \+ 3\]\s*(<=|<)\s*x0\s*\|\|\s*b\[o\]\s*(>=|>)\s*x1\s*\|\|\s*'
                  r'b\[o \+ 4\]\s*(<=|<)\s*y0\s*\|\|\s*b\[o \+ 1\]\s*(>=|>)\s*y1\s*\|\|\s*'
                  r'b\[o \+ 5\]\s*(<=|<)\s*z0\s*\|\|\s*b\[o \+ 2\]\s*(>=|>)\s*z1\s*\)', text)
    if not m:
        raise ValueError('overlaps: unknown form, review the model')
    ops = m.groups()
    pairs = [(ops[i], ops[i + 1]) for i in (0, 2, 4)]
    if len(set(pairs)) != 1:
        raise ValueError('overlaps: axes differ, review the model')
    return pairs[0]


def parse_cull_ops(text):
    """The (low-side, high-side) comparison operators of `missesMeshBox` for x, y and z."""
    m = re.search(r'missesMeshBox\s*=\s*' + r'\s*\|\|\s*'.join(
        r'meshBox\.Max\.%s\s*(<=|<)\s*bx\.Min\.%s\s*\|\|\s*bx\.Max\.%s\s*(<=|<)\s*meshBox\.Min\.%s' % (ax, ax, ax, ax)
        for ax in 'xyz'), text)
    if not m:
        raise ValueError('cull: unknown missesMeshBox form, review the model')
    g = m.groups()
    return [(g[0], g[1]), (g[2], g[3]), (g[4], g[5])]


def cmp(op, a, b):
    return {'<': a < b, '<=': a <= b, '>': a > b, '>=': a >= b}[op]


def contact_rows(timeout_ms, overlaps_text=None, cull_text=None, prefix=''):
    overlaps_text = overlaps_text or span('mesh_ops/ExactMeshArrangement.cs', 'static bool overlaps(double[] b, int i')
    cull_text = cull_text or span('mesh_ops/ExactMeshArrangement.cs', 'void cull(List<AxisAlignedBox3d>[]')
    lo_op, hi_op = parse_overlap_ops(overlaps_text)
    low, high, q0, q1, p = z3.Reals('box_low box_high query_low query_high shared_point')
    # a point shared by the closed box and the closed query interval on one axis
    contact = [low <= high, q0 <= q1, low <= p, p <= high, q0 <= p, p <= q1]
    # overlaps() = !(b.max < q.min || b.min > q.max) per axis; a rejection on one axis rejects the box
    rejected = z3.Or(cmp(lo_op, high, q0), cmp(hi_op, low, q1))
    # meshBox.Max < bx.Min || bx.Max < meshBox.Min on each of x, y and z: a closed contact on all three axes must not miss
    cull_contact, miss_any = [], []
    for ax, (m_low, m_high) in zip('xyz', parse_cull_ops(cull_text)):
        b0, b1, k0, k1, pt = z3.Reals(f'bx_min_{ax} bx_max_{ax} mesh_min_{ax} mesh_max_{ax} shared_{ax}')
        cull_contact += [b0 <= b1, k0 <= k1, b0 <= pt, pt <= b1, k0 <= pt, pt <= k1]
        miss_any += [cmp(m_low, k1, b0), cmp(m_high, b1, k0)]
    meshes = z3.Or(miss_any)
    return [row(prefix + 'overlap_test_never_rejects_a_closed_contact', contact, rejected, 'unsat', timeout_ms),
            row(prefix + 'cull_mesh_box_test_never_culls_a_closed_contact', cull_contact, meshes, 'unsat', timeout_ms)]


def union_find_rows(timeout_ms, cull_text=None, prefix=''):
    """The union-find of cull(): the smaller triangle index is the root, find halves paths. Four nodes, find(3) unrolled."""
    cull_text = cull_text or span('mesh_ops/ExactMeshArrangement.cs', 'void cull(List<AxisAlignedBox3d>[]')
    m = re.search(r'while \(parent\[x\] != x\) \{\s*parent\[x\] = (parent\[parent\[x\]\]|x);', cull_text)
    link = re.search(r'if \(ra < rb\) parent\[(\w+)\] = (\w+); else parent\[(\w+)\] = (\w+);', cull_text)
    if not m or not link:
        raise ValueError('union-find: unknown form, review the model')
    halving = m.group(1)
    N = 4
    parent = z3.Array('parent', z3.IntSort(), z3.IntSort())
    valid = [z3.And(0 <= z3.Select(parent, i), z3.Select(parent, i) <= i) for i in range(N)]

    def root(arr, x):
        for _ in range(N):
            x = z3.Select(arr, x)
        return x

    def find(arr, x):
        for _ in range(N):
            px = z3.Select(arr, x)
            if halving == 'x':
                arr = z3.If(px != x, z3.Store(arr, x, x), arr)
            else:
                arr = z3.If(px != x, z3.Store(arr, x, z3.Select(arr, px)), arr)
                x = z3.If(px != x, z3.Select(arr, x), x)
        return arr, x

    x0 = z3.Int('start')
    after, r = find(parent, x0)
    pres = valid + [0 <= x0, x0 < N]
    bad_find = z3.Or(r != root(parent, x0), z3.Select(after, r) != r,
                     z3.Or([z3.Select(after, i) > i for i in range(N)]),
                     z3.Or([root(after, i) != root(parent, i) for i in range(N)]))
    # link: ra, rb distinct roots; `if (ra < rb) parent[A] = B; else parent[C] = D`
    ra, rb = z3.Ints('root_a root_b')
    pres_link = valid + [0 <= ra, ra < N, 0 <= rb, rb < N, ra != rb,
                         z3.Select(parent, ra) == ra, z3.Select(parent, rb) == rb]
    names = {'ra': ra, 'rb': rb}
    A, B, C, D = (names[g] for g in link.groups())
    linked = z3.If(ra < rb, z3.Store(parent, A, B), z3.Store(parent, C, D))
    bad_link = z3.Or(z3.Or([z3.Select(linked, i) > i for i in range(N)]),
                     root(linked, ra) != z3.If(ra < rb, ra, rb), root(linked, rb) != z3.If(ra < rb, ra, rb))
    return [row(prefix + 'path_halving_keeps_roots_and_the_smaller_index_order', pres, bad_find, 'unsat', timeout_ms),
            row(prefix + 'smaller_root_link_keeps_the_smaller_index_order', pres_link, bad_link, 'unsat', timeout_ms)]


def winding_obligations(timeout_ms):
    rows = contact_rows(timeout_ms)
    ov = span('mesh_ops/ExactMeshArrangement.cs', 'static bool overlaps(double[] b, int i')
    cull = span('mesh_ops/ExactMeshArrangement.cs', 'void cull(List<AxisAlignedBox3d>[]')
    loose_ov = ov.replace('b[o + 3] < x0', 'b[o + 3] <= x0', 1).replace('b[o + 4] < y0', 'b[o + 4] <= y0', 1) \
                 .replace('b[o + 5] < z0', 'b[o + 5] <= z0', 1)
    loose_culls = {ax: cull.replace(f'meshBox.Max.{ax} < bx.Min.{ax}', f'meshBox.Max.{ax} <= bx.Min.{ax}', 1) for ax in 'xyz'}
    assert loose_ov != ov and all(t != cull for t in loose_culls.values())
    controls = [
        ('overlap_test_never_rejects_a_closed_contact_control_touching_rejected',
         contact_rows(timeout_ms, overlaps_text=loose_ov)[0])]
    for ax, text in loose_culls.items():
        controls.append((f'cull_mesh_box_test_never_culls_a_closed_contact_control_touching_culled_on_{ax}',
                         contact_rows(timeout_ms, cull_text=text)[1]))
    for name, control in controls:
        control['name'] = name
        control['expected'] = 'sat'
        rows.append(control)
    rows += union_find_rows(timeout_ms)
    halving_x = cull.replace('parent[x] = parent[parent[x]];', 'parent[x] = x;', 1)
    swapped = cull.replace('if (ra < rb) parent[rb] = ra; else parent[ra] = rb;',
                           'if (ra < rb) parent[ra] = rb; else parent[rb] = ra;', 1)
    assert halving_x != cull and swapped != cull
    for name, text, index in (('path_halving_keeps_roots_and_the_smaller_index_order_control_halving_sets_x_to_itself',
                               halving_x, 0),
                              ('smaller_root_link_keeps_the_smaller_index_order_control_larger_root_stays',
                               swapped, 1)):
        control = union_find_rows(timeout_ms, cull_text=text)[index]
        control['name'] = name
        control['expected'] = 'sat'
        rows.append(control)
    # Real-arithmetic lemmas (no constant of the C#). Premise: each box encloses its triangle's exact geometry.
    a, b, c, u, v, p = z3.Reals('vertex_a vertex_b vertex_c bary_u bary_v point')
    low, high = z3.Reals('lemma_box_low lemma_box_high')
    triangle = [z3.And(low <= t, t <= high) for t in (a, b, c)]
    triangle += [u >= 0, v >= 0, u + v <= 1, p == (1 - u - v) * a + u * b + v * c]
    rows.append(row('lemma_triangle_point_stays_in_the_closed_coordinate_interval', triangle,
                    z3.Or(p < low, p > high), 'unsat', timeout_ms))
    q0, q1 = z3.Reals('lemma_query_low lemma_query_high')
    parent_low, parent_high = z3.Reals('lemma_parent_low lemma_parent_high')
    rows.append(row('lemma_enclosing_node_box_keeps_every_overlapping_child',
                    [parent_low <= low, low <= high, high <= parent_high, q0 <= q1, low <= q1, high >= q0],
                    z3.Or(parent_high < q0, parent_low > q1), 'unsat', timeout_ms))
    return rows


# ---------------------------------------------------------------- cancellation and result slots

def cancellation_model(execute_text=None):
    """Three serial blocks of Execute: the token state seen at each block entry, and what the block and the status do."""
    execute_text = execute_text or span('spatial/MeshBatchQueries.cs', 'static BatchStatus Execute(')
    early = re.search(r'if \(options\.Cancel\.IsCancellationRequested\)\s*return BatchStatus\.Cancelled;', execute_text)
    skips = re.search(r'if \(cancel\.IsCancellationRequested\) \{[^}]*?return;', execute_text)
    records = re.search(r'if \(cancel\.IsCancellationRequested\) \{\s*Volatile\.Write\(ref cancelled, 1\);', execute_text)
    blocks = 3
    pre = z3.Bool('cancelled_before_the_call')
    seen = [z3.Bool(f'token_cancelled_at_entry_of_block_{b}') for b in range(blocks)]
    # a cancelled token stays cancelled
    monotone = [z3.Implies(seen[b], seen[b + 1]) for b in range(blocks - 1)] + [z3.Implies(pre, seen[0])]
    runs = [z3.Not(seen[b]) if skips else z3.BoolVal(True) for b in range(blocks)]
    admitted = [z3.And(z3.Not(pre), runs[b]) if early else runs[b] for b in range(blocks)]
    status_cancelled = z3.Or(pre if early else z3.BoolVal(False),
                             *[seen[b] if records else z3.BoolVal(False) for b in range(blocks)])
    return pre, seen, monotone, admitted, status_cancelled


def cancellation_rows(timeout_ms, execute_text=None, prefix=''):
    pre, seen, monotone, admitted, status_cancelled = cancellation_model(execute_text)
    ok_but_skipped = z3.And(z3.Not(status_cancelled), z3.Or([z3.Not(a) for a in admitted]))
    # no premise on the token over time: each block's check is read on its own, so the row also covers the parallel path's per-block read
    return [row(prefix + 'ok_status_means_every_block_wrote_its_slots', [z3.BoolVal(True)], ok_but_skipped, 'unsat', timeout_ms)]


def cancellation_obligations(timeout_ms):
    rows = cancellation_rows(timeout_ms)
    execute = span('spatial/MeshBatchQueries.cs', 'static BatchStatus Execute(')
    base = 'ok_status_means_every_block_wrote_its_slots'
    unrecorded = execute.replace('Volatile.Write(ref cancelled, 1);', '', 1)
    assert unrecorded != execute
    control = cancellation_rows(timeout_ms, execute_text=unrecorded)[0]
    control['name'] = base + '_control_skip_not_recorded_in_the_status'
    control['expected'] = 'sat'
    rows.append(control)
    # Reachability in the same model: a late token (after the last block entry) leaves Ok with every slot written; a
    # token seen at the second block entry gives Cancelled with the first block written (the 1,025-query replay).
    pre, seen, monotone, admitted, status_cancelled = cancellation_model()
    rows.append(row('reachable_ok_status_with_every_block_admitted',
                    monotone + [z3.Not(status_cancelled)] + admitted, z3.Not(pre), 'sat', timeout_ms))
    rows.append(row('reachable_second_block_skip_leaves_the_first_block_written',
                    monotone + [status_cancelled, admitted[0], z3.Not(admitted[1])], z3.Not(pre), 'sat', timeout_ms))
    # Index lemma under the permutation premise on SortedOrder (pinned for drift detection only).
    i, j = z3.Ints('admitted_index other_index')
    order = z3.Array('order', z3.IntSort(), z3.IntSort())
    inverse = z3.Array('inverse_order', z3.IntSort(), z3.IntSort())
    perm = [z3.Select(inverse, z3.Select(order, i)) == i, z3.Select(inverse, z3.Select(order, j)) == j]
    rows.append(row('lemma_distinct_indices_write_distinct_slots_under_a_permutation', perm + [i != j],
                    z3.Select(order, i) == z3.Select(order, j), 'unsat', timeout_ms))
    return rows


def run(timeout_ms=120000):
    source_contract()
    pilots = {}
    for name, spec in (('refcounts', refcount_obligations), ('winding_geometry', winding_obligations),
                       ('cancellation', cancellation_obligations)):
        pilots[name] = report(spec(timeout_ms))
    return dict(z3=z3.get_version_string(), passed=all(p['passed'] for p in pilots.values()), pilots=pilots,
                assumptions=['stored vertex counts are shorts that FlipEdge increments once for each of c and d',
                             'the culling boxes enclose each triangle exactly',
                             'SortedOrder returns a permutation (pinned for drift detection only)',
                             'a cancelled token never runs again (needed only by the two reachability rows)',
                             'RefCountVector.increment is pinned for drift detection only'])
