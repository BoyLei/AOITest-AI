"""Small parser rejection checks only; no AOI, benchmark, or fake passing gate."""
import json
from pathlib import Path
from types import SimpleNamespace
import unittest

import VerifyZ03 as gate


class Guards(unittest.TestCase):
    def test_duplicate_json_and_manifest(self):
        with self.assertRaises(ValueError):
            gate.load('{"failed":0,"failed":0}')
        line = "0" * 64 + "  same"
        with self.assertRaises(ValueError):
            gate.manifest_pairs((line + "\n" + line).encode())

    def test_text_count_cannot_replace_assertions(self):
        for name, (footer, count, _) in gate.TEXT.items():
            with self.assertRaises(ValueError):
                gate.check_text(name, [footer])
            with self.assertRaises(ValueError):
                gate.check_text(name, ["PASS invented"] * count + [footer])

    def test_summary_only_cannot_close_campaign(self):
        row = dict(summary=True, assertions=1915, negativeApplied=False, failures=0)
        with self.assertRaises(ValueError):
            gate.check_campaign(gate.Z02, [json.dumps(row)])

    def test_summary_only_cannot_close_precision(self):
        row = dict(summary=True, assertions=177, precisionProbes=23, failures=0)
        with self.assertRaises(ValueError):
            gate.check_precision(json.dumps(row).encode())

    def test_missing_independent_original_remains_pending(self):
        verified, pending = [], []
        gate.check_independent_precision(None, None, None, {}, {}, verified, pending)
        self.assertEqual(verified, [])
        self.assertEqual(len(pending), 1)
        self.assertIn("original Windows", pending[0])

    def test_missing_x08_does_not_pass(self):
        verified, pending = [], []
        gate.x08(SimpleNamespace(repo=Path(__file__).resolve().parent), verified, pending)
        self.assertEqual(verified, [])
        self.assertEqual(len(pending), 1)
        self.assertIn("X08 executable not installed", pending[0])


if __name__ == "__main__":
    unittest.main()
