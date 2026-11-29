"""Unit tests and source-contract drift checks for alpha_wrap_estimate."""
from pathlib import Path
import tempfile
import unittest

import alpha_wrap_estimate as pilot
from check_pilot_obligations import ROOT, run_test, source_contract


class AlphaWrapEstimateTests(unittest.TestCase):
    def test_obligations_and_replays(self):
        run_test(self, pilot.run, 'Z3_ALPHA_WRAP_ESTIMATE_REPORT')

    def test_models_parse_the_source_and_fail_on_unknown_forms(self):
        # an unknown NormBits form and an unknown comparison fail instead of being modelled as something else
        with self.assertRaises(ValueError):
            pilot.norm_bits_obligations(('BitConverter.DoubleToInt64Bits(d == 0.0 ? 0.0 : d)', 'Foo(d)'))
        with self.assertRaises(ValueError):
            pilot.coarsening_cap_obligations(('if (coarse / alpha > cap)', 'if (coarse != cap)'))
        # the mutated reruns of the grid obligations read the clamps: the upper literal 9e3 lowers the clamp
        rows = pilot.grid_saturation_obligations(('Math.Min(9e18,', 'Math.Min(9e3,'))
        self.assertTrue(all(r[3] == 'sat' for r in rows if 'quotient' in r[0]))
        self.assertEqual(pilot._cell_clamp(('Math.Min(9e18,', 'Math.Min(9e3,')), 9000)

    def test_source_drift_is_rejected(self):
        cases = [
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'const double SafeGridLimit = 4503599627370496.0;',
             'const double SafeGridLimit = 1e18;'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'return ExactPoint3.ScaleB(Math.Sqrt(ds.LengthSquared), e);',
             'return Math.Sqrt(ds.LengthSquared);'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'static long NormBits(double d) => BitConverter.DoubleToInt64Bits(d == 0.0 ? 0.0 : d);',
             'static long NormBits(double d) => BitConverter.DoubleToInt64Bits(d);'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'exactKeys = !(workCell > 0) || (2.0 / workCell > SafeGridLimit);',
             'exactKeys = false;'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'public static readonly double ThinFactor = 0.2;',
             'public static readonly double ThinFactor = 0.5;'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'IsThinThickness(Math.Abs(volume[root]), area[root], workAlpha, alpha, scaleExp)',
             'IsThinThickness(Math.Abs(volume[root]), area[root], alpha, alpha, 0)'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'var key = (NormBits(p.x), NormBits(p.y), NormBits(p.z));',
             'var key = (0L, 0L, 0L);'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'Math.Max(-9e18, Math.Min(9e18, Math.Floor(v / cell)))',
             'Math.Floor(v / cell)'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'Math.Min(9e18,',
             'Math.Min(9e3,'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'if (m >= FastScaleMin && m <= FastScaleMax) {',
             'if (m >= FastScaleMin) {'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'return 2 * absVolume / area < limit;',
             'return 2 * absVolume / area <= limit;'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'return openingWork > width;',
             'return openingWork >= width;'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'public const double WeldCells = 8.0;',
             'public const double WeldCells = 4.0;'),
            (pilot.ESTIMATE_SOURCE, pilot.ESTIMATE_ANCHORS,
             'maxAbs / cell <= SafeGridLimit',
             'maxAbs / cell <= 1e18'),
            (pilot.WRAP_SOURCE, pilot.WRAP_ANCHORS,
             'coarse = Math.Sqrt(EstimateDensity * effectiveArea / MaxEstimatedTriangles);',
             'coarse = EstimateDensity * effectiveArea / MaxEstimatedTriangles;'),
            (pilot.WRAP_SOURCE, pilot.WRAP_ANCHORS,
             'if (coarse / alpha > cap)',
             'if (coarse / alpha < cap)'),
        ]
        for rel, anchors, old, new in cases:
            with self.subTest(rel=rel, old=old):
                with tempfile.TemporaryDirectory() as tmp:
                    dst = Path(tmp) / rel
                    dst.parent.mkdir(parents=True, exist_ok=True)
                    text = (ROOT / rel).read_text(encoding='utf-8-sig')
                    self.assertIn(old, text)
                    dst.write_text(text.replace(old, new, 1), encoding='utf-8')
                    with self.assertRaises(ValueError):
                        source_contract(rel, anchors, root=Path(tmp))


if __name__ == '__main__':
    unittest.main()
