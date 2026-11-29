"""Check the MeshAlphaWrap carving & empty-ball model and reject source drift."""
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase

import alpha_wrap_carving
from check_pilot_obligations import ROOT, run_test, source_contract


class AlphaWrapCarvingTests(TestCase):
    def test_alpha_wrap_carving_obligations(self):
        run_test(self, alpha_wrap_carving.run, 'Z3_ALPHA_WRAP_CARVING_REPORT')

    def test_controls_name_existing_obligations(self):
        for builder, controls in ((alpha_wrap_carving.empty_ball_obligations, alpha_wrap_carving.EMPTY_BALL_CONTROLS),
                                  (alpha_wrap_carving.rescaling_obligations, alpha_wrap_carving.RESCALING_CONTROLS)):
            names = {row['name'] for row in builder(8000)}
            self.assertTrue({target for _, target in controls} <= names)

    def test_source_drift_invalidates_the_model(self):
        for source, anchors, before, after in (
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'return c >= 0 && roundMark[c] == roundMarkValue;',
             'return false;'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'if (label_of(n) != Outside)\n                        continue;\n                    if (roundPool.Count',
             'if (false && label_of(n) != Outside)\n                        continue;\n                    if (roundPool.Count'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'roundInner[c] = roundMarkValue;',
             'roundInner[c] = 0;'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'if (round_marked(q)) { clash = true; break; }',
             'if (false && round_marked(q)) { clash = true; break; }'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'round_mark(g.C); round_mark(g.N);',
             'round_mark(g.C);'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             '// carve: writes label[c] only (n is read: it can be the outside cell of other gates of the round)\n                    round_mark(g.C);',
             '// carve: dropped mark'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'label[g.C] = Outside;',
             'label[g.N] = Outside;'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'const double FastW2Min = 1.1830521861667747e-271;',
             'const double FastW2Min = 0;'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'int shift1 = eu + preShift - wExp, shift2 = ev + preShift - wExp;',
             'int shift1 = eu - wExp, shift2 = ev - wExp;'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'x = ScaleVec((n1 + ScaleVec(n2, ev - eu)) / denom, shift1);',
             'x = ScaleVec((n1 + ScaleVec(n2, eu - ev)) / denom, shift1);'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             '(a == 0 || a2 >= 4 * MinNormal)',
             '(a == 0 || a2 >= MinNormal)'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'double t = Math.Min(Math.Abs(t0), Math.Abs(t1));',
             'double t = Math.Max(Math.Abs(t0), Math.Abs(t1));'),
            (alpha_wrap_carving.WRAP_SOURCE, alpha_wrap_carving.WRAP_ANCHORS,
             'if (!(Math.Min(t0, t1) > 0) && !(Math.Max(t0, t1) < 0))',
             'if (!(Math.Min(t0, t1) > 0))'),
            (alpha_wrap_carving.DELAUNAY_SOURCE, alpha_wrap_carving.DELAUNAY_ANCHORS,
             'if (n >= 0 && seen.Add(n)) plan.Reads.Add(n);',
             '// omit boundary neighbor from Reads'),
            (alpha_wrap_carving.DELAUNAY_SOURCE, alpha_wrap_carving.DELAUNAY_ANCHORS,
             'cn[4 * pc.Outer + pc.OuterFacet] = id;',
             '// omit neighbor link write'),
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
