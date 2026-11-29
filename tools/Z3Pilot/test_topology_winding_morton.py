import os
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

from check_pilot_obligations import run_test
from check_pilot_obligations import ROOT, source_contract
from topology_winding_morton import BATCH_ANCHORS, BATCH_PATH, EDGE_ANCHORS, EDGE_PATH, PILOTS, WINDING_ANCHORS, WINDING_PATH


_RUNS = {}


def _cached_run(name):
    if name not in _RUNS:
        _RUNS[name] = PILOTS[name](int(os.environ.get('Z3_PILOT_TIMEOUT_MS', '120000')))
    return _RUNS[name]


class TopologyWindingMortonTests(unittest.TestCase):
    def test_pilots(self):
        for name in PILOTS:
            with self.subTest(pilot=name):
                run_test(self, lambda timeout, name=name: _cached_run(name), 'Z3_TOPOLOGY_WINDING_MORTON_REPORT')

    def test_every_unsat_row_has_a_sat_mutant_or_is_a_lemma(self):
        for name in PILOTS:
            with self.subTest(pilot=name):
                rows = _cached_run(name)['obligations']
                names = {row['name']: row for row in rows}
                for row in rows:
                    if '__mutant_' in row['name']:
                        self.assertEqual(row['expected'], 'sat', row['name'])
                        self.assertIn(row['name'].split('__mutant_')[0], names, row['name'])
                    elif row['expected'] == 'unsat' and not row['name'].startswith('lemma_'):
                        self.assertTrue(any(k.startswith(row['name'] + '__mutant_') for k in names), row['name'])
                    if row['expected'] == 'unsat' and row.get('has_premises') and '__mutant_' not in row['name']:
                        self.assertIn('premises_satisfiable__' + row['name'], names)
                        self.assertEqual(names['premises_satisfiable__' + row['name']]['result'], 'sat')

    def test_source_drift_is_detected(self):
        for path, anchors, before, after in (
                (EDGE_PATH, EDGE_ANCHORS, 'set_triangle_edges(t0, ecd, edb, ebc);', 'set_triangle_edges(t0, ecd, ebc, edb);'),
                (WINDING_PATH, WINDING_ANCHORS, 'case Operations.Intersection: return count == winding.Length;',
                 'case Operations.Intersection: return count >= winding.Length - 1;'),
                (WINDING_PATH, WINDING_ANCHORS, 'm == 0 || Operation == Operations.Intersection', 'true'),
                (BATCH_PATH, BATCH_ANCHORS, 'Math.Min(1023, MathUtil.ToIntSaturating(u * 1024))', 'MathUtil.ToIntSaturating(u * 1024)'),
                (BATCH_PATH, BATCH_ANCHORS, 'v = (v | v << 4) & 0x30c30c3;', 'v = (v | v << 4) & 0x30c30c2;')):
            with self.subTest(mutation=before), TemporaryDirectory() as directory:
                original = (ROOT / path).read_text(encoding='utf-8-sig')
                altered = original.replace(before, after, 1)
                self.assertNotEqual(original, altered)
                copy = Path(directory) / path
                copy.parent.mkdir(parents=True)
                copy.write_text(altered, encoding='utf-8')
                with self.assertRaisesRegex(ValueError, 'review the solver transcription'):
                    source_contract(path, anchors, root=Path(directory))


if __name__ == '__main__':
    unittest.main()
