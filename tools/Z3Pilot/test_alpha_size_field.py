"""Check the AlphaSizeField model and reject source drift."""
import os
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase

import alpha_size_field
from check_pilot_obligations import ROOT, run_test, source_contract


_RUN = {}


def _cached_run(timeout_ms):
    # one model run shared by the tests of this file (the rows are solved once)
    if 'result' not in _RUN:
        _RUN['result'] = alpha_size_field.run(timeout_ms)
    return _RUN['result']


class AlphaSizeFieldTests(TestCase):
    def test_size_field_obligations(self):
        run_test(self, _cached_run, 'Z3_ALPHA_SIZE_FIELD_REPORT')

    def test_every_unsat_obligation_has_a_mutated_rerun_that_is_sat(self):
        rows = _cached_run(int(os.environ.get('Z3_PILOT_TIMEOUT_MS', '120000')))['obligations']
        unsat = [row['name'] for row in rows if row['expected'] == 'unsat']
        self.assertGreaterEqual(len(unsat), 9)
        for name in unsat:
            controls = [row for row in rows if row['name'].startswith(name + '__control_')]
            self.assertTrue(controls, name)
            for row in controls:
                self.assertEqual('sat', row['result'], row['name'])

    def test_source_drift_invalidates_the_model(self):
        for before, after in (
            ('const double MinNormal = 2.2250738585072014e-308;',
             'const double MinNormal = 0;'),
            ('radius = hasReach ? (alpha0 - alphaMin) / slope : 0;',
             'radius = (alpha0 - alphaMin) / slope;'),
            ('return coordinate == 0 ? 0 : BitConverter.DoubleToInt64Bits(coordinate);',
             'return BitConverter.DoubleToInt64Bits(coordinate);'),
            ('if (d2 >= MinNormal && !double.IsInfinity(d2))',
             'if (d2 > 0)'),
            ('double lower = ExactInterval.Down(minAlpha + ExactInterval.Down(slope * boxDist));',
             'double lower = minAlpha + slope * boxDist;'),
            ('const double ThinIndexLimit = 9e18;', 'const double ThinIndexLimit = 1e18;'),
            ('double h = alphaMin / 2;', 'double h = alphaMin;'),
            ('hasReach = alpha0 > alphaMin && slope > 0;', 'hasReach = alpha0 > alphaMin;'),
            ('return d > 0 ? Math.Max(0, ExactInterval.Down(d * (1.0 - 8 * MathUtil.Epsilon))) : 0;',
             'return d > 0 ? d : 0;'),
            ('dist = d2 >= MinNormal ? Math.Sqrt(d2) : SafeDistance(diff);', 'dist = Math.Sqrt(d2);'),
            ('if (!(dist <= radius)) return;', 'if (dist > radius) return;'),
        ):
            with self.subTest(mutation=before), TemporaryDirectory() as directory:
                root = Path(directory)
                original = (ROOT / alpha_size_field.SOURCE).read_text(encoding='utf-8-sig')
                altered = original.replace(before, after, 1)
                self.assertNotEqual(original, altered)
                copy = root / alpha_size_field.SOURCE
                copy.parent.mkdir(parents=True)
                copy.write_text(altered, encoding='utf-8')
                with self.assertRaisesRegex(ValueError, 'review the solver transcription'):
                    source_contract(alpha_size_field.SOURCE, alpha_size_field.ANCHORS, root=root)
