"""Unit tests and source-contract drift checks for delaunay3_cospherical."""
from pathlib import Path
import tempfile
import unittest

import delaunay3_cospherical as pilot
from check_pilot_obligations import ROOT, run_test, source_contract


class Delaunay3CosphericalZ3Tests(unittest.TestCase):
    def test_obligations_and_replays(self):
        run_test(self, pilot.run, 'Z3_DELAUNAY3_COSPHERICAL_REPORT')

    def test_source_drift_is_rejected(self):
        # 9 unique-context drift mutations covering all 7 distinct DT_ANCHORS (including CellVolume and plan_insert star-shape)
        cases = [
            ('return SafeDistance(a, b) <= minSeparation;',
             'return a.DistanceSquared(b) <= minSeparation * minSeparation;'),
            ('return ExactPoint3.ScaleB(us.Cross(vs).Dot(ws) / 6.0, eu + ev + ew + ecx + ecy + ecz + pu + pv + pw);',
             'return us.Cross(vs).Dot(ws) / 6.0;'),
            ('int shift = maxE - 1000;',
             'int shift = 0;'),
            ('if (n < 0)\n                                return InsertResult.Outside;',
             'if (n < 0)\n                                break;'),
            ('foreach (int v in boundaryVerts)\n                if (WithinSeparation(vertices[v], p, minSeparation)) return InsertResult.TooClose;\n\n            if (support) {',
             'foreach (int v in boundaryVerts)\n                if (vertices[v].DistanceSquared(p) <= minSeparation * minSeparation) return InsertResult.TooClose;\n\n            if (support) {'),
            ('if (n < 0) { outside = true; break; }\n                            inCavity.Add(n);',
             'if (n < 0) { outside = false; break; }\n                            inCavity.Add(n);'),
            ('if (!vset.Contains(cv[4 * c + i])) return InsertResult.Failed;\n            foreach (int v in boundaryVerts)\n                if (WithinSeparation(vertices[v], p, minSeparation)) return InsertResult.TooClose;',
             'if (!vset.Contains(cv[4 * c + i])) return InsertResult.Failed;\n            foreach (int v in boundaryVerts)\n                if (vertices[v].DistanceSquared(p) <= minSeparation * minSeparation) return InsertResult.TooClose;'),
            ('InCircumsphere(n, p, vertices.Count) > 0) {\n                        mark[n]',
             'InCircumsphere(n, p, vertices.Count) >= 0) {\n                        mark[n]'),
            ('const double FastScaleMax = 1.6069380442589903e60; // 2^200',
             'const double FastScaleMax = 1.8526734277970591e78; // 2^200'),
            ('for (int k = nb; k < nt; ++k)\n                free_cell(plan.Cavity[k]);',
             'for (int k = nt; k < nb; ++k)\n                free_cell(plan.Cavity[k]);'),
        ]
        for old, new in cases:
            with self.subTest(old=old[:50]):
                with tempfile.TemporaryDirectory() as tmp:
                    dst = Path(tmp) / pilot.DT_SOURCE
                    dst.parent.mkdir(parents=True, exist_ok=True)
                    text = (ROOT / pilot.DT_SOURCE).read_text(encoding='utf-8-sig')
                    self.assertEqual(text.count(old), 1, f'expected unique match for {old!r}')
                    dst.write_text(text.replace(old, new, 1), encoding='utf-8')
                    with self.assertRaises(ValueError):
                        source_contract(pilot.DT_SOURCE, pilot.DT_ANCHORS, root=Path(tmp))

    def test_every_unsat_row_is_a_lemma_or_has_a_sat_control(self):
        result = pilot.run(120000)
        rows = {r['name']: r for r in result['obligations']}
        for name, row in rows.items():
            if row['expected'] != 'unsat' or name.startswith('lemma_'):
                continue
            controls = [r for n, r in rows.items() if n.startswith(name + '_control') and r['expected'] == 'sat']
            self.assertTrue(controls, f'{name}: neither a lemma_ nor a sat control')
            for r in controls:
                self.assertEqual(r['result'], 'sat', r['name'])

    def test_constants_come_from_the_source(self):
        lo, hi = pilot._fast_bounds(pilot._source_text())
        self.assertEqual((lo, hi), (2.0 ** -200, 2.0 ** 200))
        self.assertEqual(pilot._membership_operator(pilot._source_text()), '>')


if __name__ == '__main__':
    unittest.main()
