"""Only rejection probes and local source checks. No world, test execution or receipts."""
import json
import subprocess
import sys
import unittest

import VerifyZ03 as gate


class Z03Guards(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.frozen = gate.binding()
        cls.name = "StaticExternalConsumer --post-z01"

    def test_local_binding(self):
        head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=gate.ROOT, text=True).strip()
        self.assertEqual(self.frozen["head"], head)
        for key in ("productSha256", "suiteSha256"):
            self.assertRegex(self.frozen[key], r"^[a-f0-9]{64}$")
        with self.assertRaisesRegex(ValueError, "stale product"):
            gate.tree([gate.WORLD / "Contracts/Public/Values.cs"], gate.PRODUCT, "product")
        with self.assertRaisesRegex(ValueError, "stale suite"):
            gate.tree([gate.TESTS / "FinalStaticPublic/Program.cs"], gate.SUITE, "suite")
        with self.assertRaisesRegex(ValueError, "stale Z02"):
            gate.tree([], gate.CAMPAIGN, "Z02")

    def test_cli_rejects_historical_fixture_and_unknown_card(self):
        fixture = gate.TESTS / "StaticV2/gate-fixture.json"
        for card, reason in (("ST-C00", "invalid choice"), ("ST-Z03", "wrong V3 plan")):
            result = subprocess.run([sys.executable, "-B", gate.__file__, "--card", card,
                                     "--plan", fixture, "--evidence", fixture,
                                     "--evidence-sha256", gate.sha(fixture.read_bytes())],
                                    capture_output=True, text=True)
            self.assertEqual(result.returncode, 2)
            self.assertIn(reason, result.stderr)
            self.assertEqual(result.stdout, "")

    def test_missing_unknown_and_duplicate(self):
        for data in ('{}', '{"ST-Z03":true}', '{"ST-T14":"PASS"}',
                     '{"A21":true,"A21":true}', '{"T04-X08":true,"T04-X07":true}'):
            with self.subTest(data=data), self.assertRaises(ValueError):
                gate.verify(data, self.frozen)
        with self.assertRaisesRegex(ValueError, "unknown run"):
            gate.check_run("StaticExternalConsumer --pre-z01", {}, self.frozen)

    def test_rejects_stale_or_empty_run_before_counting_it(self):
        # An empty result is intentionally invalid even with the correct local binding.
        frozen = dict(self.frozen, campaignSha256=gate.CAMPAIGN)
        empty = dict(frozen, actualProviderId=gate.FISH, stdout="", stderr="", exitCode=0)
        for key in frozen:
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "stale " + key):
                gate.check_run(self.name, {**empty, key: "0" * 64}, frozen)
        for change, error in (({"actualProviderId": "FishMMO"}, "actual Fish"),
                              ({"exitCode": 1}, "execution"), ({"exitCode": False}, "execution"),
                              ({"stderr": "FAIL"}, "execution"), ({}, "zero assertions")):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, error):
                gate.check_run(self.name, {**empty, **change}, frozen)

    def test_positive_footers_are_insufficient(self):
        for name, (footer, count, _) in gate.TEXT.items():
            for lines in ([footer], ["PASS duplicate"] * count + [footer],
                          [f"PASS unknown{i}" for i in range(count)] + [footer]):
                with self.subTest(name=name), self.assertRaises(ValueError):
                    gate.check_text(name, lines)

    def test_no_summary_only_campaign_or_false_negative(self):
        for name in (gate.Z02, *gate.NEGATIVE):
            with self.assertRaisesRegex(ValueError, "zero assertions"):
                gate.check_campaign(name, ['{"assertions":0}'])
            summary = dict(summary=True, assertions=1915, failures=0, negativeApplied=False)
            with self.assertRaisesRegex(ValueError, "incomplete|marker"):
                gate.check_campaign(name, [json.dumps(summary)])
            if name in gate.NEGATIVE:
                summary.update(failures=1, negativeApplied=True, error="negative.control.must.fail")
                with self.assertRaisesRegex(ValueError, "first failure"):
                    gate.check_campaign(name, [json.dumps(summary)])

    def test_negative_requires_typed_first_failure(self):
        name = gate.Z02 + " --negative=drop-static"
        _, label = gate.NEGATIVE[name]
        summary = dict(summary=True, assertions=1, failures=1, negativeApplied=True, error=label)
        for frame, passed in ((True, False), (1, 0)):
            failure = dict(label=label, frame=frame, passed=passed)
            with self.assertRaisesRegex(ValueError, "first failure"):
                gate.check_campaign(name, ["{}", json.dumps(failure), json.dumps(summary)])

    def test_recorder_and_static_identity_required(self):
        with self.assertRaisesRegex(ValueError, "recorderStatic"):
            gate.stream(dict(frame=0, model=[], expectedStatic=[], rawStatic=[], recorderStatic=[{}], staticDelta=0),
                        "Static", {})
        owner = dict(WorldId=49002, SessionId=7)
        for value in (None, dict(Owner=owner, Slot=None, Generation=1),
                      dict(Owner=owner, Slot=0, Generation=False)):
            with self.assertRaisesRegex(ValueError, "identity"):
                gate.identity(value)
        with self.assertRaisesRegex(ValueError, "identity"):
            gate.identity(dict(Owner=owner, Slot=0, Generation=1), static=True)

    def test_invalid_model_and_duplicate_key(self):
        owner = dict(WorldId=49002, SessionId=7)
        handle = dict(Owner=owner, Slot=0, Generation=1)
        key = dict(Owner=owner, SceneId=101, SceneEpoch=1, LocalId=11)
        for zone in (99, True, None):
            model = [dict(observer=handle, statics=[dict(key=key, zone=zone)])]
            with self.assertRaisesRegex(ValueError, "model state"):
                gate.stream(dict(frame=9, model=model), "Static", {})
        duplicate = [dict(key=handle, zone=zone) for zone in (1, 2)]
        with self.assertRaisesRegex(ValueError, "model state"):
            gate.stream(dict(frame=0, model=[dict(observer=handle, dynamic=duplicate)]), "Dynamic", {})
        with self.assertRaisesRegex(ValueError, "non-integer"):
            gate.load('{"WorldId":49002.0}')


if __name__ == "__main__":
    unittest.main()
