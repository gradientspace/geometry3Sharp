"""Check the AlphaWrapOracle pruning model and reject source drift."""
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase

import alpha_wrap_oracle
from check_pilot_obligations import ROOT, run_test, source_contract


class AlphaWrapOracleTests(TestCase):
    def test_oracle_obligations(self):
        run_test(self, alpha_wrap_oracle.run, 'Z3_ALPHA_WRAP_ORACLE_REPORT')

    def test_source_drift_invalidates_the_model(self):
        for before, after in (
            ('if (gap2 >= MinNormal && !double.IsInfinity(gap2))\n                return gap * gap > gap2;',
             'if (gap2 >= MinNormal && !double.IsInfinity(gap2) && gap * gap >= MinNormal)\n                return gap * gap > gap2;'),
            ('if (lim >= MinNormal && !double.IsInfinity(lim))\n                return gap > lim;',
             'if (lim > 0 && !double.IsInfinity(lim))\n                return gap > lim;'),
            ('double bmin = Math.Min(u0, v0) + Math.Min(u1, v1) + Math.Min(u2, v2);',
             'double bmin = Math.Max(u0, v0) + Math.Min(u1, v1) + Math.Min(u2, v2);'),
            ('double bmax = Math.Max(u0, v0) + Math.Max(u1, v1) + Math.Max(u2, v2);',
             'double bmax = Math.Min(u0, v0) + Math.Max(u1, v1) + Math.Max(u2, v2);'),
            ('double lo = ExactInterval.Down(mn - o), hi = ExactInterval.Up(mx - o);',
             'double lo = mn - o, hi = mx - o;'),
            ('ta = ExactInterval.Down(lo * (lo >= 0 ? invLo : invHi));',
             'ta = ExactInterval.Down(lo * (lo >= 0 ? invHi : invLo));'),
        ):
            with self.subTest(mutation=before), TemporaryDirectory() as directory:
                root = Path(directory)
                original = (ROOT / alpha_wrap_oracle.SOURCE).read_text(encoding='utf-8-sig')
                altered = original.replace(before, after, 1)
                self.assertNotEqual(original, altered)
                copy = root / alpha_wrap_oracle.SOURCE
                copy.parent.mkdir(parents=True)
                copy.write_text(altered, encoding='utf-8')
                with self.assertRaisesRegex(ValueError, 'review the solver transcription'):
                    source_contract(alpha_wrap_oracle.SOURCE, alpha_wrap_oracle.ANCHORS, root=root)
