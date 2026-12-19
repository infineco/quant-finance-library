import math
import unittest

from run import COUNTS, compare, summary


class GateTests(unittest.TestCase):
    def setUp(self):
        self.expected = {f"{area}/{i}": (0., 1e-6, 0.) for area, n in COUNTS.items() for i in range(n)}
        self.actual = dict.fromkeys(self.expected, 0.)

    def test_exact_limit_and_zero_reference(self):
        self.actual["swap/0"] = 1e-6
        rows = compare(self.expected, self.actual)
        self.assertTrue(all(row["passed"] for row in rows))
        self.assertIsNone(rows[0]["relative_error"])
        self.assertIn("**PASS**", summary(rows))

    def test_relative_tolerance_scales_with_signed_reference(self):
        self.expected["swap/0"] = (-10000., 1e-6, 1e-10)
        self.actual["swap/0"] = -10000. + 1.9e-6
        self.assertTrue(all(r["passed"] for r in compare(self.expected, self.actual)))
        self.actual["swap/0"] += 2e-7
        self.assertFalse(all(r["passed"] for r in compare(self.expected, self.actual)))

    def test_gap_is_reported(self):
        self.actual["hedge/1"] = -1.01e-6
        rows = compare(self.expected, self.actual)
        self.assertEqual([r["case"] for r in rows if not r["passed"]], ["hedge/1"])
        self.assertIn("**FAIL**", summary(rows))

    def test_nonfinite_or_invalid_tolerance(self):
        for bad in [math.inf, -math.inf, math.nan]:
            self.actual["asian/1"] = bad
            with self.assertRaises(ValueError):
                compare(self.expected, self.actual)
        self.actual["asian/1"] = 0.
        self.expected["asian/1"] = (0., -1., 0.)
        with self.assertRaises(ValueError):
            compare(self.expected, self.actual)

    def test_lot3_coverage_is_required_per_area_even_if_total_is_unchanged(self):
        for area in ("fx", "quanto", "bermudan", "bond", "inflation", "cds"):
            with self.subTest(area=area):
                expected, actual = self.expected.copy(), self.actual.copy()
                expected["swap/extra"] = expected.pop(f"{area}/0")
                actual["swap/extra"] = actual.pop(f"{area}/0")
                with self.assertRaisesRegex(ValueError, "Unexpected coverage"):
                    compare(expected, actual)

    def test_missing_extra_or_jointly_omitted_cases(self):
        self.actual["unexpected"] = 1.
        with self.assertRaises(ValueError):
            compare(self.expected, self.actual)
        del self.actual["unexpected"], self.actual["sabr/1"]
        with self.assertRaises(ValueError):
            compare(self.expected, self.actual)
        del self.expected["sabr/1"]
        with self.assertRaises(ValueError):
            compare(self.expected, self.actual)
