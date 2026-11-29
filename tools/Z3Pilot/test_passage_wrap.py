"""Check the PassageWrap model and reject source drift."""
import os
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase

import passage_wrap
from check_pilot_obligations import ROOT, run_test, source_contract


_REPORT = {}


def _cached_run(timeout_ms=None):
    """passage_wrap.run, computed once per module run (the solver queries are the cost of the tests)."""
    timeout_ms = timeout_ms or int(os.environ.get('Z3_PILOT_TIMEOUT_MS', '120000'))
    if timeout_ms not in _REPORT:
        _REPORT[timeout_ms] = passage_wrap.run(timeout_ms)
    return _REPORT[timeout_ms]


class PassageWrapTests(TestCase):
    def test_passage_wrap_obligations(self):
        run_test(self, _cached_run, 'Z3_PASSAGE_WRAP_REPORT')

    def test_every_unsat_row_is_a_lemma_or_has_a_sat_control(self):
        rows = _cached_run()['obligations']
        names = {row['name'] for row in rows}
        for row in rows:
            if row['expected'] != 'unsat' or row['name'].startswith(('lemma_', 'design_doc_lemma_')):
                continue
            controls = [n for n in names if n.startswith(row['name'] + '_control')]
            with self.subTest(row=row['name']):
                self.assertTrue(controls, 'an unsat row of the code needs a mutated rerun')
                for control in controls:
                    self.assertEqual('sat', next(r['result'] for r in rows if r['name'] == control))

    def test_source_drift_invalidates_the_model(self):
        for source, anchors, before, after in (
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'const double MinNormal = 2.2250738585072014e-308;',
             'const double MinNormal = 0;'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'double oneMinusU = (r - p) / r;',
             'double oneMinusU = 1.0 - u;'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'if (d2 >= 4 * MinNormal && !double.IsInfinity(d2))',
             'if (d2 >= MinNormal && !double.IsInfinity(d2))'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'double halfLen = ExactInterval.Up(0.5 * len);',
             'double halfLen = 0.5 * len;'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'if (m == it.a || m == it.b) {',
             'if (false && (m == it.a || m == it.b)) {'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'r - p >= NearBlockedFraction * r',
             'r - p > NearBlockedFraction * r'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'NearBlockedFraction = 9.5367431640625e-07;',
             'NearBlockedFraction = 9.765625e-04;'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'NearOneMinusKSquared = 9.765625e-04;',
             'NearOneMinusKSquared = 9.5367431640625e-07;'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             '&& (1 - k * k) >= NearOneMinusKSquared)',
             ')'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'OrdinaryMax = 1.2676506002282294e30;',
             'OrdinaryMax = 1e300;'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'double disc = k * k + (1.0 - k) * (1.0 + k) * diffSq;',
             'double disc = k * k + (1.0 - k) * (1.0 - k) * diffSq;'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'double halfSum = ExactInterval.Down(ExactInterval.Down(0.5 * fa) + ExactInterval.Down(0.5 * fb));',
             'double halfSum = ExactInterval.Down(0.5 * fa) + ExactInterval.Down(0.5 * fb);'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'return MeshAlphaWrap.EstimateDensity * ((total / alpha) / alpha);',
             'return MeshAlphaWrap.EstimateDensity * total / alpha / alpha;'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'if (Math.Abs(dot) >= 4 * MinNormal && !double.IsInfinity(dot)) {',
             'if (!double.IsInfinity(dot) && !double.IsNaN(dot)) {'),
            (passage_wrap.SOURCE, passage_wrap.ANCHORS,
             'return SafeLength(qa - (proj * mq) * sab);',
             'return SafeLength(qa - (proj * ratio) * ab);'),
        ):
            with self.subTest(source=source, mutation=before), TemporaryDirectory() as directory:
                root = Path(directory)
                original = (ROOT / source).read_text(encoding='utf-8-sig')
                altered = original.replace(before, after, 1)
                self.assertNotEqual(original, altered)
                copy = root / source
                copy.parent.mkdir(parents=True)
                copy.write_text(altered, encoding='utf-8')
                with self.assertRaisesRegex(ValueError, 'review the solver transcription'):
                    source_contract(source, anchors, root=root)
