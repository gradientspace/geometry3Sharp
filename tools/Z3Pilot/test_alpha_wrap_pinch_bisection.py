"""Unit tests and source-contract drift checks for alpha_wrap_pinch_bisection."""
from pathlib import Path
import tempfile
import unittest

import alpha_wrap_pinch_bisection as pilot
from check_pilot_obligations import ROOT, run_test, source_contract


class AlphaWrapPinchBisectionZ3Tests(unittest.TestCase):
    def test_obligations_and_replays(self):
        run_test(self, pilot.run, 'Z3_ALPHA_WRAP_PINCH_BISECTION_REPORT')

    def test_source_drift_is_rejected(self):
        # drift mutations covering every pinned anchor (6 wrap, 1 oracle) via digest mismatch
        cases = [
            (pilot.WRAP_SOURCE, pilot.WRAP_ANCHORS,
             'internal const double PullMaxOffsets = 2.0;',
             'internal const double PullMaxOffsets = 4.0;'),
            (pilot.WRAP_SOURCE, pilot.WRAP_ANCHORS,
             'dir = (cc - q) / dist;',
             'dir = (q - cc) / dist;'),
            (pilot.WRAP_SOURCE, pilot.WRAP_ANCHORS,
             'if (insert) {\n                    if (steiner >= MaxSteinerPoints) {',
             'if (insert) {\n                    if (steiner > MaxSteinerPoints) {'),
            (pilot.WRAP_SOURCE, pilot.WRAP_ANCHORS,
             'if (inserted == 0)\n                    break;',
             'if (inserted < 0)\n                    break;'),
            (pilot.WRAP_SOURCE, pilot.WRAP_ANCHORS,
             'if (PullPinchPoints && pulled_pinch_point(c, cc, depth, out p)) {',
             'if (pulled_pinch_point(c, cc, depth, out p)) {'),
            (pilot.WRAP_SOURCE, pilot.WRAP_ANCHORS,
             'if (!(dx >= offset && dx <= PullMaxOffsets * offset))',
             'if (!(dx >= offset))'),
            (pilot.ORACLE_SOURCE, pilot.ORACLE_ANCHORS,
             'double disc = B * B - A * C;\n            if (disc < 0) return -1;\n            double t = (-B - Math.Sqrt(disc)) / A;\n            return (t >= 0 && t <= tmax) ? t : -1;',
             'double disc = B * B - A * C;\n            if (disc <= 0) return -1;\n            double t = (-B - Math.Sqrt(disc)) / A;\n            return (t >= 0 && t <= tmax) ? t : -1;'),
        ]
        for src, anchors, old, new in cases:
            with self.subTest(src=src, old=old[:45]):
                with tempfile.TemporaryDirectory() as tmp:
                    dst = Path(tmp) / src
                    dst.parent.mkdir(parents=True, exist_ok=True)
                    text = (ROOT / src).read_text(encoding='utf-8-sig')
                    self.assertEqual(text.count(old), 1, f'expected unique match in {src} for {old!r}')
                    dst.write_text(text.replace(old, new, 1), encoding='utf-8')
                    with self.assertRaisesRegex(ValueError, 'review the solver transcription'):
                        source_contract(src, anchors, root=Path(tmp))

    def test_every_code_obligation_has_a_mutated_control_and_lemmas_are_labelled(self):
        # an unsat row without the lemma_ prefix reads the C# text and needs a *_control_* row that is sat
        rows = (pilot.pull_pinch_geometry_obligations() + pilot.refine_non_manifold_loop_obligations()
                + pilot.lipschitz_bisection_obligations())
        controls = [r[0] for r in (pilot.band_mutation_rows() + pilot.loop_mutation_rows() + pilot.sphere_entry_mutation_rows())]
        for name, _prem, _goal, expected, _logic in rows:
            if expected == 'unsat' and not name.startswith('lemma_'):
                with self.subTest(name=name):
                    self.assertTrue(any(c.startswith(name + '_control_') for c in controls), name)
        for c in controls:
            self.assertFalse(c.startswith('lemma_'), c)


if __name__ == '__main__':
    unittest.main()
