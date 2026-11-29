from pathlib import Path
import tempfile
import unittest

from check_pilot_obligations import run_test
import continuous_collision as ccd


class ContinuousCollisionTests(unittest.TestCase):
    def test_corner_bound_culling_and_subnormal_mutant(self):
        run_test(self, ccd.run, 'Z3_CONTINUOUS_COLLISION_REPORT')

    def test_source_coupling(self):
        source = (ccd.ROOT / ccd.SOURCE).read_text(encoding='utf-8')
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / ccd.SOURCE
            path.parent.mkdir()
            for old, new in (
                ('FilterAbsolute = 16', 'FilterAbsolute = 0'),
                ('lo > threshold || hi < -threshold', 'lo >= threshold || hi <= -threshold'),
                # one occurrence at a time: the pin of each call site must see its own change
                ('if (lo > threshold || hi < -threshold)\n                        return true;',
                 'if (lo >= threshold || hi < -threshold)\n                        return true;'),
                ('double threshold = thresholds[axis];\n                if (lo > threshold',
                 'double threshold = thresholds[axis];\n                if (lo >= threshold'),
                ('double lo = Math.Min(lo0, lo1), hi = Math.Max(hi0, hi1);', 'double lo = Math.Max(lo0, lo1), hi = Math.Max(hi0, hi1);'),
                ('UpdateTClip(lo0, hi0, lo1, hi1, threshold, ref clipAlphaLo, ref clipAlphaHi);',
                 'UpdateTClip(lo0, hi0, lo1, hi1, threshold + 1, ref clipAlphaLo, ref clipAlphaHi);'),
                ('ExactInterval.Of(lo0) - ExactInterval.Of(thr)) / (ExactInterval.Of(lo0) - ExactInterval.Of(lo1))).Lo',
                 'ExactInterval.Of(lo0) - ExactInterval.Of(thr)) / (ExactInterval.Of(lo0) - ExactInterval.Of(lo1))).Hi'),
            ):
                with self.subTest(old=old):
                    changed = source.replace(old, new)
                    self.assertNotEqual(changed, source)
                    path.write_text(changed, encoding='utf-8')
                    with self.assertRaisesRegex(ValueError, 'review the solver transcription'):
                        ccd.source_contract(Path(tmp))

    def test_start_markers_are_unique(self):
        source = (ccd.ROOT / ccd.SOURCE).read_text(encoding='utf-8')
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / ccd.SOURCE
            path.parent.mkdir()
            for start, _end, _digest in ccd.SPANS:
                with self.subTest(start=start):
                    self.assertEqual(1, source.count(start))
                    path.write_text(source + '\n// ' + start + '\n', encoding='utf-8')
                    with self.assertRaisesRegex(ValueError, 'not unique'):
                        ccd.source_contract(Path(tmp))
